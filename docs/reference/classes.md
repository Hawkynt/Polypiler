# Classes

Reference objects in the IR: a class whose objects have an identity and mutable fields, made by its
constructors, with instance and static methods, properties and static fields - as a C# `sealed
class` or `record`, a JavaScript `class` and a constructor function of ECMAScript 5 are. The IR
states the semantics once (`IrNew` in `Polypiler.Core.IR/Objects`), the interpreter enforces them,
and both backends reproduce them in every target profile, with single inheritance, abstract classes,
interfaces, virtual dispatch, base calls and type tests (see
[inheritance, interfaces and dispatch](#inheritance-interfaces-and-dispatch)).
Related: [repository README](../../README.md) · [value records](records.md) ·
[module state](module-state.md) · [IR and analysis](../architecture/IR.md).

## The object model

- **Declarations.** An `IrClassType` is a declaration of `IrModule.Types` beside the structs: its
  fields (`IrField`s with a visibility), and its members, which `DefineMembers` gives it once -
  `IrConstructor`s, `IrMethod`s, `IrProperty`s and its static fields. `Inherit` gives it its `Base`
  and its `Interfaces`; `IsSealed` and `IsAbstract` say what the source says.
- **Bodies.** The body of a constructor or a method is a function of the module (`IrModule.Functions`),
  which the member names; every pass that walks the functions of a module walks the members too. The
  function of a constructor or an instance method takes the receiver, `this`, as its first
  parameter, which the body never assigns; a static method has none. Such a function is reached
  through its class only: an `IrCall` of it is allowed only as the first statement of another
  constructor of the class, which is how one constructor chains to another (`this(…)`).
- **Properties.** An auto-property is a field of the class, its `BackingField`; it is read and
  written as that field. A computed property is a pair of accessor methods (`IrMethodKind.Getter`,
  `Setter`).
- **Static fields** are globals of the module ([module state](module-state.md)) named `Class.field`
  that the class owns; the backends write them as members of their class, as visible as the global's
  `Visibility` says (#2601).
- **Nesting.** `IrTypeDeclaration.Nesting` (#2601) says where the source declares a class, an interface
  or an enum: inside a class or an interface of the module (`Outer`), or inside the class of the module
  itself (`Outer` none, a Kotlin `object` the module is named after), under the name it has there. The
  name in the IR stays unique; the verifier refuses a nesting without a name, in an enum, in a type of
  another module or in itself. A target with nested types writes the type inside the other one, any
  other beside the rest.
- **One instance.** A class with an `Instance` (`DefineInstance`, #2598) has exactly one object, as a
  Kotlin `object` has: the global `Instance` names, which one of the statements the module's
  initializer begins with makes, with the constructor that takes nothing. Nothing else makes an
  object of the class or writes the global, so every read of the global is the instance. The statement
  runs where the global is first read and not when the module is loaded (#3967): an instance nothing
  reads is never made, the constructor itself still finds `null`, and what it throws reaches the first
  use. The interpreter does so, and C#, which writes the instance as a read-only static member of the
  class and the constructor as private. For every other target a function of the module makes the
  instance and each read calls it (`IrInstances.ByFunctions`), except where the constructor only gives
  its fields values that depend on nothing: no run can tell when that happens, and the initializer
  makes it. There a constructor that threw is not run again and a later use finds `null`.
- **Value.** `DefineValue` gives a class the value its source language has (#2599): `Equality`, a
  function `(T, T) → bool` of the module that says whether two objects are equal, with the
  `EqualityFields` of which two equal objects hold the same number (the same bits, or two NaNs),
  characters, reference or equal objects, `Text`, a function `T → str` that writes an object as
  the source does, and `Hash`, a function `T → i32` that gives its hash code where the source computes
  one itself, as a Kotlin class's own `hashCode` (#2834). It changes no node: the module's own comparisons and texts call the functions, and
  `IrReferenceEquals` stays identity. A target may make them the class's own equality, hash code and
  text for its callers; a record compares its fields and has no equality of its own.
- **Identity.** An object is never copied: an assignment, an argument, a result and a field copy
  the reference, so a write through one copy is seen through every other. `IrReferenceEquals`
  compares identities; `null` (`IrNull`) is a reference that names no object.
- **Construction.** `IrNew` evaluates its arguments, makes the object with every field at its
  default - zero, false, the default struct, `null`, and no array - and runs the constructor on it.
  A constructor that does not chain first runs the field initializers of the class, which the
  frontend has written at its start, in declaration order.
- **Null.** Reading or writing a field of `null`, calling an instance method on it and reading an
  element or the length of an array field that holds no array trap with `IrTrap.NullReference`. A
  field read and a method call trap once the target is evaluated, before any argument; a field write
  and a setter - an assignment in both languages - evaluate the value first. That is what node does
  (`o.m(f())` throws before `f` runs, `o.f = f()` after it).
- **Records.** A class with `IsRecord` compares by value as well: `IrStructEquals` on it is null-safe
  (two `null`s are equal, `null` and an object are not) and compares the fields, a record field by
  the same equality; `IrReferenceEquals` stays identity. `new Range(2, 9) == new Range(2, 9)` is
  `True`, `ReferenceEquals(new Range(2, 9), new Range(2, 9))` is `False` - .NET 10.

## Nodes and verifier rules

| Node | Meaning | Verifier |
| --- | --- | --- |
| `IrNew(Type, Constructor, Arguments)` | a new object | class of the module; a constructor of that class; one argument per parameter after the receiver |
| `IrNull(Type)` | the reference to no object | a reference type of the module |
| `IrMethodCall(Type, Method, Target, Arguments)` | a call of an instance method on `Target`, or of a static method without one | a method of a class of the module; a target exactly for an instance method, of the method's class; arguments and result as the function declares |
| `IrReferenceEquals(Left, Right)` | identity | two references of one class |
| `IrFieldLoad` / `IrFieldStore` on an object | a field of the object | the field is one of the class's own; a read-only field is written only by a constructor of its class through the receiver |
| `IrStructEquals` on a record class | null-safe value equality | the class is a record |
| `IrClassType.Equality`, `EqualityFields`, `Text`, `Hash` | the value of the class in its source language | a function of the module and no member, `(T, T) → bool`, of no record; fields of the class's own, none without an equality; a function of the module and no member, `T → str`; one, `T → i32` |
| `IrClassType.Instance` | the one object of the class | a global of the module of the class's type without an initializer; a class that is not abstract, with a constructor that takes nothing; made by one of the statements the initializer begins with, each of which makes an instance; no other `IrNew` of the class and no other write of the global |
| `IrMethodCall` with `Kind` `Virtual`, `Interface`, `Base` | the nearest override of the receiver's class; the implementation of an interface method; the method named, on `this` | see [dispatch](#inheritance-interfaces-and-dispatch) |
| `IrTypeTest(Value, Target)` | whether the reference names an object of the class or interface; false for `null` | a reference; a class or interface of the module |
| `IrCast(Type, Value)` | the reference itself for `null` or an object of the type; else the trap `InvalidCast` | the same |
| `IrAsCast(Type, Value)` | the reference for an object of the type, else `null`; never traps | the same |

The members themselves: every constructor and method names a function of the module that no other
member names; an instance member's function takes the receiver of its class first; a constructor
returns nothing; a getter takes nothing and returns a value, a setter takes one value and returns
nothing; an auto-property's field is the class's own and of its type; a static field is a global of
the module; a constructor that does not chain gives every read-only array field an array; no global
holds an object.

## C# frontend

| Construct | IR | Status |
| --- | --- | --- |
| `sealed class`, a class nothing in the file derives from, `record` / `record class` | `IrClassType` (sealed) | supported |
| files of such types without a static class | a module named after the first public type, `Rc4Module` ([rules](../architecture/CSHARP-FRONTEND.md#parsing-binding-and-the-import-boundary)) | supported |
| a class, a record, an interface or an enum in a class, to any depth (#3667) | a type of the module with its `Nesting`, under its own name or, where another type has that too, with the class around it in front, `Tree_Node` | supported |
| a struct, a `ref struct`, a delegate, a static class or a generic class in a class (#3667) | as beside it, without `Nesting`; the static class is never the one the module is named after | supported |
| a class, a record class or a generic class in one or more `partial` parts, in one file or several (#3684) | one `IrClassType` with the members, bases and modifiers of all parts, in the order of the files and, in each, of the text; the initializers run in that order, as the C# compiler has them. A diagnostic names the file of the part | supported |
| a `partial` struct, interface, method or property | - | `PLY1002`: "a partial struct", "a partial interface", "a partial method", "a partial property" |
| a private or `protected` member of a class around used by a type nested in it (#3667) | the member is `Internal`, and so are the private types its signature shows, as few targets let a nested type reach it; a virtual member and its overrides are so together | supported |
| a type nested in a generic class, in an interface or in a struct; a `protected` type | - | `PLY1002`: "a type nested in a generic class", "a type nested in an interface", "a type nested in a struct", "a protected class" |
| instance, static and `readonly` fields, field initializers, `{ 1, 2 }` without `new int[]` among them; `const` | fields, owned globals; a constant is folded into every use | supported |
| constructors, overloads, `this(…)` | `IrConstructor`s; the chained call first | supported |
| `record R { … }` and `record R;` without a parameter list, a copy constructor `R(R other)` (#3608) | the `IrConstructor` without parameters, which stays beside a copy constructor; the copy constructor runs its body and no initializers, as in C# | supported |
| `record R(int A, int B = 3)` (#3608) | the constant at every `new` that leaves the argument out | supported |
| `record R(int A) { public int A { get; init; } = A & 7; }`, a member written out in place of a positional parameter (#3608) | a member like any other, whose initializer reads the parameter | supported |
| `required` properties and fields (#3608) | members as without it: the C# compiler has checked every `new`, and the C# that is written does not repeat the modifier | supported |
| instance and static methods, overloads | `IrMethod`s (overloads share the name); the function of each further one is `Class.Get2`, with the first number that names no other member of the class (#3070) | supported |
| a method, static or not, with a `ref`, `out` or `in` parameter that is `private` or `internal` (#3702), or that a member of the source other than itself calls (#4471) | a function of the module, `Cpu_Step`, that takes the object first, and no `IrMethod`; no other module sees it, which the caveat `cs-method-by-reference` says of a `public` or `protected` one; the members and private types it uses are `Internal` ([storage references](storage-references.md#frontends-and-backends)) | supported |
| `o.M(ref x)` of such a method (#4471) | the call of the function with `o` first; where `o` is `null` the function traps before it does anything, by the field of the object it reads first or by a test in front of its body | supported |
| `o?.M(ref x)`; a `public` or `protected` method with such a parameter that nothing but itself calls; a virtual or overriding method, one of an interface or of a generic class, and a constructor with one (#2150) | - | `PLY1002`: "ConditionalAccessExpression", "the public method M, which takes a parameter by reference and which nothing in the source calls", `ref`, `out`, `in` |
| `C[]` of a class, a record class or an interface of the source (#4474): `new C[] { … }`, `[ … ]`, `params C[]`, `a[i]`, `a[i].M()`, `a[i] = o`, `foreach`, `Length`, `Clone()`; `new C[n]` where every element is given before one can be read, by the proof of the rows (#4343) | an array of references; an object of a derived class in a literal is an `IrCast` to `C` | supported |
| `new C[n]` whose elements may be read while they are `null`; an array of a derived class as one of its base, whose stores .NET checks; `Array.Copy`, `Fill` and `Resize` on one; a static field `C[]`; `C[,]`, `C[][]`, `Span<C>` (#4474) | - | `PLY1002`: "new C[n], an array of objects without its elements, which .NET fills with null", "an array of D as an array of C, whose stores .NET checks", "Array.Copy on an array of objects", "a static field of the type C[]", the type |
| `base.V()` of a virtual method in a method that is such a function (#3702) | - | `PLY1002`: "a call of the virtual base.V in a method that takes a parameter by reference" |
| `this[…]` with one or more parameters, `x[i]`, `x[i] = v`, `x[i] op= v` and `x[i]++` (#3955) | methods `GetItem` and `SetItem`, `GetItem2` for a further indexer or where the class has the name; the object and the indices are evaluated once | supported |
| an indexer that is virtual, abstract, of an interface, an explicit implementation, returns by reference, or has an `init` accessor or a parameter with a modifier or a default value; `x[^1]`, `x[a..b]` and named indices on one; `x[i]++` as a value where C# does not always take it | - | `PLY1002` naming it |
| auto-properties (`get`/`set`/`init`, initializers), computed properties (blocks, `=>`) | `IrProperty` with a backing field, or accessor methods | supported |
| `this`, `null`, `==`/`!=`/`is null`/`is not null`/`ReferenceEquals` on references | `IrLocalRef` of the receiver, `IrNull`, `IrReferenceEquals` | supported |
| `==`, `!=`, `Equals(T)` of a record | `IrStructEquals` | supported |
| `new C(…) { P = v }` in a declaration, an assignment or a `return` | `IrNew`, then the stores into the object | supported |
| `f(new C(…) { P = v })`, inside an expression that always makes the object, and makes it before anything that could trap or that it could change (#4079) | a temporary in front of the statement with the `IrNew` and the stores | supported; refused anywhere else |
| `class B : A`, `abstract class`, `abstract`/`virtual`/`override`/`sealed override` methods | `Base`, `IrMethod.Dispatch` | supported |
| `interface I { … }` with methods and properties, `class C : A, I`, implicit and explicit implementation, interface inheritance | `IrInterfaceType`, `Interface` calls | supported |
| `T I.M() …`, `T I.P => …`, `T I.P { get … set … }`: explicit implementations | a public method or property with the name of the member of the interface (#3313) | supported |
| `T P { get; } = v;` and any other automatic property that implements a property of an interface, implicitly or explicitly (#3651) | a private field `_p` - `_p2` where the class, a base class or a derived class has that name - and accessors with `Implements`: the class itself reads and writes the field, other code calls the accessors; a private setter is none; `init` is a setter | supported |
| `class B : A, I { }` where members of `A`, which does not name `I`, implement it (#3657) | the member of `A` is `Virtual`; `B` has an override with `Implements`: a method calls it, `base.M(…)`, an accessor returns or writes the field of an automatic property or repeats the code of a written one, whose private members are `Internal` then. An abstract member needs none: the class that overrides it implements the interface | supported |
| such a member that is a `sealed override`, an iterator, a property whose code names `base` or a private type, or one of a class the file does not declare | - | `PLY1002`: "a sealed override of a base class that implements I.M", "an iterator of a base class that implements a member of an interface", "a property of a base class that implements I.P with 'base' or a private type", "a member of Exception that implements I.Message" |
| `readonly T[] F;`, `T[] P { get; }` that a constructor may leave without an array, for no statement at the top of its body gives it one (#3680) | a field that is not read-only and may be `null` | supported |
| an explicit implementation beside a member of its name (for two methods: of the same parameter types), or over or under one in a base class | - | `PLY1002`: "an explicit implementation beside a member of its name, P", "new member hiding" |
| `base.M(…)`, `: base(…)`, `protected`, `private protected` and `protected internal` (as protected) | `Base` calls, the base constructor first | supported |
| static abstract methods and properties of an interface | nothing of the module; a [strategy](generics.md#strategies) calls those of its type argument | supported |
| `x is T`, `x is not T`, `if (x is T t)` with `t` used in the branch, `x as T`, `(T)x`, upcasts | `IrTypeTest`, `IrAsCast`, `IrCast`; an upcast is the value | supported |
| `string P => …`, `string P { get; }` of an interface, `static string S = "…"`, `string F = "…"`, `string P { get; set; } = ""`, a `string` parameter of a primary constructor (#3616) | a property, a global or a field of the type `str` | supported |
| `string F;`, `string P { get; }` that every constructor without `this(…)` assigns, itself or in a tuple, in a statement of its body; in front of it the constructor reads no such field, calls no method and no computed property of the object, hands `this` on nowhere and neither returns nor jumps (#3616) | a field of the type `str` | supported |
| `static int P => 5`, `static ReadOnlySpan<T> T => [1, 2]` and the other static properties that are constants (#3896) | a constant or a table of the module, `C_P`, as of a static class ([module state](module-state.md)) | supported |
| `static T P => …`, `static T P { get { … } }` that computes (#4360) | a static `IrMethod` `P` of the class, which every read calls | supported |
| `static T P { get; set; }`, `static T P { get; } = v;` that is no constant (#4360) | an owned global, as a static field is | supported; a setter with a body is `PLY1002`: "a static property with a setter of its own" |
| a record with a field or an automatic property of the type `string`, `T[][]`, `bool[]`, `Memory<T>`, a delegate, a tuple of objects, a struct that may be missing, a collection of more than numbers, or another such record (#4406); a record that writes its own `Equals(R)` | a class that is no record of the IR; `==`, `!=` and `Equals(R)` call the function `R_Equals`: the same reference, or both present and every field equal, or the written `Equals`. A public one whose fields compare without an array or a collection names it as its `Equality` | supported. An array, a collection and an object that is no record are compared by the reference, as .NET does; in C# written back, `==` outside the module compares references, `Equals` the values |
| the comparison of such a record with a field of a delegate, a `Memory<T>`, a tuple of objects, an interface, a struct without an equality or with a `DateTime`; `Contains`, `IndexOf`, a key and `EqualityComparer<R>` of one | - | `PLY1002`: "the equality of R, whose field F has the type T"; "Contains of R, which compares by a function of its own" |
| any other `string F;` or `string P { get; set; }`, which is `null` until it is assigned (#4346) | a field of the type `str` that starts as `null`; what may be `null` is followed ([strings that may be `null`](optional-values.md#c-strings-that-may-be-null)) | supported |
| a field of the type `T` of a generic class that is `null` where `T` is `string`; a string field or automatic property of a generic record | - | `PLY1002`: "a string field that may be null, F"; "a field of the type str" |
| a virtual or interface call on `this` reachable from a constructor | - | `PLY1002`: "a virtual call on 'this' during construction" |
| `new` or silent member hiding, a default interface method, a static interface member with a body, a generic interface, overriding a member of `object`, a virtual or abstract property, a record in a hierarchy, a base class or interface the file does not declare, a field initializer of a derived class that is not a constant | - | `PLY1002` naming it |
| `c ? new A() : new B()` and a `switch` expression whose arms are objects of several classes (#3964) | returned, an `if` with a return in each branch; elsewhere the first branch goes through a variable of the common base class or interface | supported |
| a generic method of a class, a generic class in a hierarchy ([generics](generics.md)), an event, an indexer, an operator, a finalizer, a static constructor of a generic class or one that shows when it runs ([module state](module-state.md), #3737), a static property of a generic class, an accessor with its own accessibility, `with`, a string field, an object initializer inside an expression | - | `PLY1002` naming it |

## JavaScript frontend

| Construct | IR | Status |
| --- | --- | --- |
| `class C { constructor(){…} m(){…} get p(){…} set p(v){…} static s(){…} }` | `IrClassType` | supported |
| `f = e;`, `#f`, `#m()`, `static f = e;` | fields (a private one `_f`), private members, owned globals | supported |
| `function C(a) { this.a = a; }` with `C.prototype.m = function …`, `Object.defineProperty(C.prototype, "p", { get, set })`, `C.s = function …`, `C.k = value` at the top level | `IrClassType` | supported |
| `new C(…)`, `this.f`, `this.m(…)`, `C.s(…)`, `o.p = v` through a setter | `IrNew`, field and method nodes | supported |
| `null`; `===`/`!==` between objects or with `null` | `IrNull`, `IrReferenceEquals` | supported |
| `class B extends A`, `super(…)` as the first statement, `super.m(…)`, `super.p` of a getter | hierarchy, `Base` calls | supported |
| `super.m(…)` as a statement where no class of the file above has `m` (#3691) | the arguments, then a call of `$notFunction_m`, which throws node's TypeError `(intermediate value).m is not a function`; refused where node may find something: an accessor of the key or a library class above, a name of `Object.prototype` (of `Function.prototype` in a static method), a static field, a class above that the top level hands on (`Object.assign(B.prototype, …)`) | supported |
| `B.prototype = Object.create(A.prototype)`, `B.prototype.constructor = B`, `A.call(this, …)` first, `A.prototype.m.call(this, …)` | hierarchy, `Base` calls | supported |
| `x instanceof C` with a class of the file | `IrTypeTest` | supported |
| a variable reached by objects of several classes with a common base class | that base class | supported |
| `get k()` / `set k(v)` of a derived class over the accessors of `k` of its base class (#1368) | getter and setter methods that override, a `virtual` / `override` property | supported |
| `this.k = v` where `k` is a setter of the class or of a base class and no field (#1368) | a call of the setter, no field | supported |
| `get k()` and `set k(v)` of a derived class over a field `k` its base class assigns (`this.k = …`) (#1402) | the field a private one of the base class (`k$`) behind a virtual property `k` that the accessors override; every read and store of `k`, the base constructor's among them, a virtual call | supported |
| `this.f = …` in a method the constructor calls as `this.m(…)`, at any depth and transitively, each method once (#2345) | a field of the class, as one the constructor assigns itself; a method it does not call, or a function inside a called method, still adds no field | supported |
| `class D extends B { … }` without a constructor (#1369) | a constructor of the parameters of the nearest one up the lineage, calling it with them | supported |
| `x;`, a field declared without a value (#2375) | a field that holds `undefined` (`null` of an optional type) when the constructor starts, so `this.x === undefined` is a test, not `false`; a field the first statements of the constructor assign before anything else uses `this` keeps its type | supported |
| a class of its own without a constructor that declares fields, `class S { n = 4; x; }` (#2375) | an empty constructor that starts the fields | supported |
| a field that code the constructor runs reads before the constructor assigns it, `this.a = f(this); this.n = n;` with `f` reading `p.n` (#3432) | a field that holds `undefined` when the constructor starts, as a field declared without a value: `p.n - p.k` is `NaN` there. The constructor's statements are followed in order: `this.k = v` assigns `k` once `v` ran, an `if` what both branches assign, `this.m()` as a statement what the method assigns before a statement that may return; once `this` is handed on - as a value, to a method, an accessor or an arrow - a read of the key in any function the statement may call counts, whatever the object. A name the constructor gives `this` to (`let s; s = this`, `const s = this.self()`, an element of `[this]`) reads as `this` does, and the values of declared fields, `r = this.n + 1;`, run before the first statement | supported |
| a field a constructor may end without assigning: a return before the store, a branch that does not store, a throw, or a call that may throw, once `this` is held elsewhere (#3449): stored outside the object, passed to a function the file does not follow, captured by a function or arrow passed on, or returned or thrown by a helper; an object that captures `this` holds it only where that object itself becomes reachable from outside: `this.f = new C(…, v => this.m(v))` of a class of the file holds nothing where C's constructor, followed by name, keeps the arrow in its own fields and lets its own `this` go nowhere, as a BlockAbsorber does | a field that holds `undefined` when the constructor starts; a throw while nothing holds the object, `if (!x) throw …` before the store, marks nothing, nor does `super(…)`, `this.m(…)` or an accessor whose bodies, followed by name, store `this` nowhere; a throw a `catch` of the constructor catches is no exit, and a field the `try` assigns is undefined after it; nor does a field every path stores; a call may throw unless it is of `Math`, of a method of Arrays that throws on nothing of its own on an Array the constructor declares or a parameter each `new` passes one its function declares, which reaches nothing but member reads and calls (so neither `Object.freeze`, `Object.seal` nor `Object.preventExtensions`), or of functions of the file that neither throw nor call | supported |
| `o.k = v` of a key no class of `o`'s lineage declares, outside the constructor, as `this.tests[i].key = k` (#2378) | a field `k` of the nearest class of the lineage with a constructor, which starts it as `undefined`, so an object that never gets the property reads `undefined`; a class made below it for literals or for copied keys (#1388) has no field of its own for the key, and a loop that copies the keys takes it from the objects that got it and leaves the target's own value for the others (#3832, #3834); where the key stands among the others is not kept, so a loop over the keys that does more than copy them and `Object.keys` as a value are refused by name | supported |
| `delete o.k`, `delete o['k']` as a statement, of a field of the class of `o` or of a class made below it (#3834) | the field holds `undefined` and a field `k$deleted` beside it says the key is gone, which a store gives back; only a field a `delete` reaches has it, as has a field #2378 adds where a loop copies its key into an object with one of its own, which starts gone; a copy of the keys (#1388) leaves a gone key out and the target's own value as it is. A key stored again comes last in JavaScript, so `Object.keys` of such an object as a value and a loop over its keys that does more than copy them are refused by name, as are `delete` as a value, of an element, of an accessor's field, of an object the file freezes, of a `@typedef` and of a class over one of the library | supported |
| `Array.isArray(o.f)` of a field JSDoc states as `T[]` of a class a required file declares, which only `null` reaches (#2379) | `o.f !== null`: no array reaches the field, and nothing outside the translation makes the class's objects | supported |
| `b.k` of an object of a class `B` lacks `k`, which unrelated classes below declare alike, as deoxys-ii's `algorithm.SupportedKeySizes` of the `AeadAlgorithm` it states (#2437, #3556) | the object evaluated once, then tested against each nearest declaring class in the order the file declares them and read as the one it is (`IrTypeTest`, `IrCast`); an object of none traps on the last cast, where JavaScript reads `undefined`; a store into the Array it reads, `b.k[0] = 2.5` or `b.k.push(x)`, widens or grows the field of every declaring class | supported where every declaring class gives the property one IR type; two types are `PLY1102` "the property k of B, which the classes below declare as T and U", and `typeof b.k`, `Array.isArray(b.k)` and a test of `b.k` for `undefined` or `null`, which the kind of `k` would decide, are `PLY1102` "…, which only some of the classes below declare" |
| `m(a, b)` of a derived class over `m(a)` of its base: a method declared again with another number of parameters (#2371) | a method of its own that hides the base's, no override; a call of `m` through the base class stays where no object of the hiding class can reach it - the module neither makes (`new W(…)`) nor exports the hiding class or one below it, or the call is `this.m(…)` in a method every hiding class replaces without `super.m` | supported |
| a call through the base class that objects of the hiding class may run | - | `PLY1102`: "a call of m through B, whose objects may be W, which takes 2 parameters for its 1", at the call |
| a method whose parameter JSDoc states as a union of supported types, `@param {string\|uint8[]} data`, that a `typeof`, `Array.isArray` or `ArrayBuffer.isView` test of the body separates (#2744) | one method of the name per alternative, each with the `typeof` tests of the parameter decided and the branches they rule out neither typed nor lowered, those of a `?:` and the rest of a block behind an `if` that leaves it among them (#4759); the one of the alternative its base class's method takes overrides that method and comes first; a call of the file calls the one of the kind it passes. C# writes overloads (a `null` argument cast to the parameter's type), JavaScript, Python and Perl one method of the name that tests the value with `typeof`, `isinstance` or `ref` and calls the one of its kind, Rust one function per alternative, the one the trait or base class declares under the name and every other after what it takes (`feed` and `feed_str`, or `feed_bytes` beside a string `feed`; a type of no word of its own, or two alternatives of one word, spelled out: `size_i32`) | supported |
| a union no test separates, one of a parameter of a function of the module, of a method a derived class overrides, of an override whose base method takes none of the alternatives, or of two alternatives of one type | - | `PLY1101`: "parameter 'd' of 'C.Size' has no supported JSDoc type": no alternative is picked |
| specialisations a target's test cannot tell apart: a number and a string in Perl, a double before another alternative in Python, a 64-bit integer in JavaScript | - | the target refuses them by name |
| a setter JSDoc states a `BigInt` of that takes a Number too, as `BigInt` of it: `if (typeof v === 'number') v = BigInt(v);` first, or `if (typeof v === 'number') this.k = BigInt(v); else if (typeof v === 'bigint') this.k = v;` (#4775) | the property of a `BigInt`, and a method `set_k_number(v)` of a double, which converts and then sets the property; in JavaScript the one setter tests for a Number. A Number with a fraction and a NaN are the `RangeError` of `BigInt`. No such method where a branch does anything else, where a class above or below overrides the setter, or where the name is taken: the property takes a `BigInt` alone | supported |
| `get k()` of one type and `set k(v)` of another, as a setter that copies an Array into the typed array its getter returns (#2376) | getter and setter methods; in C# a getter-only property and a method `set_k(v)`, which an assignment of the property calls | supported |
| `const C = Object.freeze({ K: { name: '…', level: 1 }, … })` of members of one shape of strings, numbers and truth values (#1371) | a class `C` of read-only fields, `C.K` a new object of its values | supported |
| `Object.keys(o)` of an object of a class or a record, `Object.keys(o).forEach(key => …)`, `for (const key of Object.keys(o))` with `o[key]` and `r[key] = v` (#1373) | the Array of its keys; the body once per key, `o[key]` the field | supported |
| an object literal that reaches a place objects of a class reach, and `r[key] = o[key]` of keys the class of `r` lacks into the object of one `new` (#1388) | a class made for the literal's shape whose constructor skips its lineage; a class made for the keys copied (see [records](records.md#records-where-objects-of-a-class-are-kept-1388)) | supported |
| a local, a `return`, an assignment to a variable or an argument that takes a call of a method whose every implementation only throws, or a conditional of two such calls (#1389) | the call as a statement, then a throw of `InvalidOperationException` that is never reached; the rest of the block is dead | supported |
| the value of such a call where the method could return: an operand, an element, a branch of a conditional whose other branch has a value | - | `PLY1102`: "the value of …, a call that only throws" |
| `this.p++`, `++o.n`, `o.n--`, `--C.s` as a value: a step of a field of an object or of a static field (#1407) | a function of the module per field and form, `$stepN(o)`, which reads the field, stores it stepped in doubles and yields the old (postfix) or new (prefix) value; the receiver evaluated once; a static field the `IrStep` of its global | supported |
| a step of an accessor (`this.n++` of `get n()`), of a private field or of a field `null` reaches as well, as a value | - | `PLY1102`: "a step of the accessor n", "++ of the private field #q as a value", "++ of the field p of the type f64?" |
| a call of an overridden method on `this` reachable from a constructor, which a class derived from the one constructed implements | - | `PLY1102`: "a call of an overridden method on 'this' during construction" |
| a getter or a setter alone over a pair of its base class or over a field of it, an accessor over a field its base class declares in the class body or over a method, `Object.keys` of an object whose class has a field accessors override, members of a frozen object of two shapes, a comparison of them by identity, a write into one, `r[key] = v` of a key `r` lacks where `r` is no `const` of one `new` (#1388), a `return`, `break` or `continue` in a loop over `Object.keys` | - | `PLY1102` naming it |
| `extends` of anything but a class of the file (`Array`, `Error`, a call), `Object.setPrototypeOf`, a hierarchy that loops, a member of a base class declared again in another kind, a derived class without a constructor whose base constructor takes a rest parameter or that declares a field, a derived constructor that does not begin with the base call | - | `PLY1102` naming it |
| a computed member name, a static block, prototype mutation, a property added outside the constructor by a compound store or to a class whose lineage has no constructor (`__proto__` among them), `delete` as a value, a method taken from its object, `call`/`apply`/`bind` of a method, `this` outside a method, the class used as a value | - | `PLY1102` naming it |
| a field or a variable that values of two kinds reach, objects of two unrelated classes among them | - | `PLY1105` |

The fields of a class are those it declares and those its constructor assigns through `this`, in the
order the source first names them. The type of a field is the join of every value stored into it
anywhere in the file: a double unless the program proves an integer, as for a variable; `null` joins
with a reference into that reference. A field may hold a string, an object, an array, or an `Array`
of strings, objects or arrays, which is a list (#1365): `[new Item(t)]` is a list of one element,
and a `push`, `pop`, `splice` or `length = 0` through the field - of `this` or of another object -
makes the field a list as it does a variable. An object, an array or a function counts as true
where it is not `null`; a list, which the IR never holds `null`, as true. A parameter of a method of an exported class is called from
outside and is a double unless JSDoc states otherwise.

## C# backend

| IR | net2.0 (C# 2) | net3.5 (C# 3) | net4.6 (C# 6) | net4.8 · netstandard2.0 (C# 7.3) · netstandard2.1 · netcoreapp3.1 (C# 8) | net8.0 (C# 12) · net10.0 (C# 14) |
| --- | --- | --- | --- | --- | --- |
| class | `public sealed class C` | same | same | same | same |
| field, static field | `private int _count;`, `public static int Created = 0;`, as visible as the global; one nothing writes `static readonly`, a constant `const` (#2601) | same | same | same | same |
| a private static field | `private`, `internal` where code outside the class reads it | same | same | same | same |
| a nested class or enum | inside its class or the static class under its own name, `C.Inner`, made unique among the names there and kept from those it would hide; `private` where the source has it so and nothing outside names it (#2601) | same | same | same | same |
| a type nested in an interface | beside the others under the name of the IR | same | same | same | inside the interface, `I.Inner` (C# 8) |
| auto-property | a property over a private field `_P` | `{ get; set; }` | same | same | same; `{ get; init; }` where only constructors write it |
| get-only auto-property | a property over a `readonly` field | `{ get; private set; }` | `{ get; }` | same | same |
| computed property | accessor blocks | same | a getter alone as `=> …` | same | same |
| constructor | constructor; `: this(…)` for a chained one | same | same | same | same |
| class with a value | `sealed class C : IEquatable<C>` with `Equals(C)` (no `null`, then the equality), `Equals(object)` and `GetHashCode()` of the `EqualityFields`, or the `Hash` where there is one; `ToString()` the text; no operators, so `==` stays identity | same | same | same | same |
| class with one instance | `public sealed class C` with a `private` constructor and `public static readonly C Instance = new C();`, as visible as the class; the module's initializer no longer makes it, and is left out where that was all it did | same | same | same | same |
| record class | `sealed class C : IEquatable<C>` with `Equals(C)`, `Equals(object)`, `GetHashCode()` and null-safe `==`/`!=` | same | same | same | `public sealed record C(…)` where one constructor gives every init-only field its parameter |
| `IrNull`, `IrReferenceEquals` | `null`; `x == null` for a class without operators, `Object.ReferenceEquals` otherwise | same | same | same | same |
| `IrTrap.NullReference` | the runtime's own `NullReferenceException` | same | same | same | same |
| class with a derived class / abstract / leaf | `public class C : B, I` / `public abstract class` / `public sealed class` | same | same | same | same |
| virtual / override / sealed override / abstract method | `public virtual`, `public override`, `public sealed override`, `public abstract T M();` | same | same | same | same |
| interface; implementation | `public interface I : J { T M(); T P { get; } }`; a public method | same | same | same | same |
| base call, base constructor | `base.M(…)`, `: base(…)` (left out without arguments) | same | same | same | same |
| `IrTypeTest`, `IrAsCast`, `IrCast` | `x is T`, `x as T`, `(T)x` | same | same | same | same |
| a test of a variable whose branch declares it cast | `if (x is T) { T t = (T)x; … }` | same | same | `if (x is T t) { … }` (C# 7) | same |
| `IrTrap.InvalidCast` | the runtime's own `InvalidCastException` | same | same | same | same |

Every row is a capability row (`auto-implemented property`, `get-only auto-property`, `init accessor`,
`record class`, `pattern declaration`, the existing `expression-bodied member`); the rows of the
hierarchies exist from C# 1 on but the pattern declaration of C# 7; the init accessor and the record need the
type `IsExternalInit`, which the framework has from .NET 5. A class outside the static class reaches its helpers and
those of its constants, globals and functions it uses as members of it, which are then `internal`;
every other one keeps its visibility, and a class inside it reaches them all as they are (#2601). The
type in an interface is the capability row `nested type in an interface` (C# 8). No row needs a
helper of its own; `PLY1053` is unreachable.

## JavaScript backend

| IR | es5 (with and without `--typed-arrays`) | es2015 · es2017 · es2020 | es2022 |
| --- | --- | --- | --- |
| class | `function C(…) { … }` with methods on `C.prototype` | `class C { constructor(…) { … } m() { … } }` | same |
| overloads, overrides, implementations | one name for a method, its overrides and the interface methods they implement; an overload an object has beside it is `m$`, then `m$$` (#4905) | same | same |
| instance field | `this.f = default;` first in the constructor, then the initializers | same | `f = default;` class field |
| private member | property `_name` (not enforced; the header says so); `_name$Class` where a base or derived class has one of that name (#4741) | same | `#name`; `_name` where code outside the class uses it (#4718) |
| computed property | `Object.defineProperty(C.prototype, "p", { get: …, set: …, configurable: true })` | `get p() {…}` / `set p(v) {…}` | same |
| auto-property | a field of the property's name | same | same |
| static method | `C.s = function (…) {…};` | `static s(…) {…}` | same |
| static field | `C.created = 0;` after the constructor function | assignment after the class | `static created = 0;` |
| several constructors | a constructor that chooses `$init<k>` by `arguments.length` | same | same |
| record equality | `$equals_<Name>(a, b)`, null-safe | same | same |
| `IrNull`, `IrReferenceEquals` | `null`, `===` | same | same |
| `IrTrap.NullReference` | the engine's own `TypeError` | same | same |
| derived class | `function B(…) { A.call(this, …); … }`, then `B.prototype = Object.create(A.prototype); B.prototype.constructor = B;` | `class B extends A { constructor(…) { super(…); … } }` | same |
| virtual, override, abstract method | a method on the prototype; an abstract one is not written | a method of the class body; abstract not written | same |
| base call | `A.prototype.m.call(this, …)` | `super.m(…)` | same |
| `protected` member | `_`-prefixed property | same | same (`#` would hide it from a subclass) |
| interface | not written; `Object.defineProperty(C.prototype, "$is_I", { value: true })` on every class that implements it | same | same |
| `IrTypeTest` of a class / an interface | `x instanceof C` / `x != null && x.$is_I === true` (`$is_I(x)` for an operand that is no variable) | same | same |
| `IrAsCast` | `x instanceof C ? x : null` (`$as_C(x)` for an operand that is no variable) | same | same |
| `IrCast` | `$cast_C(x)`: `x` for `null` or an object of the type, else `throw new TypeError("invalid cast")` | same | same |
| several constructors of a derived class | `$init_<Class><k>` methods | `PLY1152`: `super(…)` cannot stand in a method | same |
| public class | `exports.C = C` (cjs), the global's property (iife) | `export class C` (esm) | same |

The rows are capability rows: `class` (2015, replacement `function`), `class accessor` (2015,
`Object.defineProperty`), `class fields` (2022, constructor assignments), `#private` (2022, `_name`),
`static fields` (2022, assignment after the class), `extends` (2015, `Object.create` chain), `super`
(2015, `Base.prototype.m.call(this, …)`), `Object`, `Object.defineProperty`, `Object.create`,
`instanceof`, `.call` and `TypeError` (5). Constructors of one arity cannot be told apart by
JavaScript, and several constructors of a derived class need `super(…)` in a method at the levels
with classes; both are `PLY1152`, nothing else is.

**Decision (privacy below ES2022).** A private member is an ordinary property with a leading
underscore at es5…es2020. The translated program cannot observe the difference; a consumer of the
exported class can, which the header of the file states
(`// Private members are '_'-prefixed properties at this level.`). A `WeakMap`-based emulation is not
used: it changes the cost of every field access.

**Decision (private members of one name in a hierarchy, #4741).** The private members of a base class and
of a derived class are properties of one object below es2022. A private member whose `_name` is written
by a base class or a derived class too - by a private member of that name, a `protected` one, or a public
one the source calls `_name` - is therefore `_name$Class`; a member that is not private keeps its name,
and so does every private member without such a namesake.

**Decision (names of overloads and overrides, #4905).** JavaScript finds a method by its name alone, on
the object and then on its classes. A method, its overrides and the interface methods they implement
have therefore one name, in whatever order a class declares them, and two methods a call may ask one
object for have two: the second gets a `$` appended. Interfaces are named first, then base classes
before derived ones, each in the order of its declarations; `toString()` comes before its overloads, as
JavaScript calls it itself. A field or property of the name, in the class or above it, moves the method
too. A method that shares its name with an unrelated one of a base class keeps it where no call of the
module reaches that one on its objects: the JavaScript method that hides another (#2371) stays what the
source calls it.

**Decision (private members used outside their class, #4718).** JavaScript lets only the class that
declares `#name` read it, while the IR lets another class of the module use a private member, as an
inner class at the second level reads the instance around the class it stands in. Such a member - a
field, a property with accessors or a method - is a property `_name` at es2022 too, and the header
says so (`// A private member that code outside its class uses is a '_'-prefixed property.`); every
other private member stays `#name`. Where a base class or a derived class has a member of that name,
or the class itself one that is not private, it is `_name$Class`, as both are properties of one object.

## Inheritance, interfaces and dispatch

A class derives from at most one class of the module (`IrClassType.Base`) and implements interfaces
(`IrInterfaceType`: methods and properties without bodies and the interfaces it extends). An object
of a derived class has the fields of its base classes first and is an object of each of them and of
every interface they implement; a reference converts to any of these implicitly and without an
effect (`IrType.IsAssignableTo`). The semantics are stated once, at `IrMethodCallKind`:

- **Dispatch.** A method is `Static`, `Instance`, `Virtual`, `Abstract` or an `Override` of a method
  of a base class (`IrMethod.Dispatch`, `Overrides`, `IsSealedOverride`); a method and its overrides
  have one signature. A `Direct` call runs the method named, a `Virtual` one the nearest override of
  the receiver's class (`IrClassType.Select`), an `Interface` one the implementation the receiver's
  class or a base class gives (`IrMethod.Implements`, `IrClassType.Implementation`), and a `Base`
  call the method of the base class named, on `this`. An accessor is `Virtual` or an `Override`
  where a derived class declares the getter or setter of its key again (#1368), never `Abstract`;
  the C# property is as `virtual` or `override` as its accessors.
- **Construction.** An object is made base first: a constructor of a derived class begins with the
  call of a constructor of its base class (or of another of its own), then writes the field
  initializers of its class. C# runs those initializers before the base constructor, JavaScript after
  `super()`: an initializer of a derived C# class is therefore admitted only when it is a constant.
- **The constructor rule.** While any constructor of an object runs, no virtual or interface call is
  made on it, directly or through a callee, a local or an argument (`IrConstruction`), that a class
  derived from the constructor's own class implements. A call that only the class itself or a base
  class implements selects a method whose fields have their values in both languages by then (#1368):
  `D() { super(); this.key = k; }` of a class that nothing derives from calls its own setter. That is where
  the two languages differ: with .NET 10 and node 22, `Base() { Init(); }` with a `Derived.Init` that
  reads a field initialized to 42 gives 42 in C# and `undefined` in JavaScript (and a class field
  `seen = -1` overwrites what `Init` wrote). No emitted form reproduces the other order, so the
  verifier refuses such a call and both frontends report it at the call. A call whose overrides
  below cannot tell the orders apart is admitted (#1402): they read no field of a class below, and
  every such field they write, each constructor of its class writes again right after the call of
  the base constructor, before anything else reaches the object - the setter of a derived class that
  the store of the base constructor runs, as JavaScript runs it, whose copy the derived constructor
  replaces. A C# source, whose field initializers run before the base constructor, keeps the strict rule.
- **Type tests.** `IrTypeTest` is false for `null`; `IrCast` lets `null` and objects of the type pass
  and traps with `IrTrap.InvalidCast` before anything later is evaluated; `IrAsCast` yields `null`
  instead.

The verifier checks that a base class and an interface are of the module, that no class derives
from a sealed class or from itself, that an override replaces a virtual method of a base class with
its name and signature, that an abstract method stands in an abstract class and has no body, that a
class that is not abstract implements every abstract and every interface method, and that each call
kind names a method it can name.

**JavaScript.** Every method of a JavaScript class is virtual; in the IR it is `Virtual` only where a
derived class of the file overrides it, so that the C# output marks it `virtual` there and nowhere
else. The parameters and results of a method and its overrides are inferred jointly: in `shapes.js`
every `area` is a double, because a product is never narrowed. A method that only throws adds
nothing to the result of its slot: a call of it has the type its overrides return, and where none
returns, as `IBlockCipherInstance.Result` of the Cipher framework calls `this.isInverse ?
this.DecryptBlock(block) : this.EncryptBlock(block)` in a class that overrides `Result` itself, the
call has no value (#1389). The declaration that takes it lowers as the call, followed by a throw
that the call never returns to, and the statements behind it, the update of a `for` loop among them,
are never written. A parameter of an override that JSDoc states nothing for takes the type JSDoc
states for it on the method it overrides, or on another override of the slot, as its result does: the
`CreateInstance(isInverse)` of an algorithm, which the file calls only through the framework's base
class, is the `bool` the base states rather than a double no call decides (#2757).

**Go.** A class is a struct held through a pointer that embeds the struct of its base class, a method some
class overrides is reached through an interface the object holds of itself, and `New…` makes an object
(#2898). A type test and a cast to a derived class are a type switch on the object (#2914). An
interface is one of Go, whose value is the object itself or `nil` (#3628). See
[Go backend](../architecture/GO-BACKEND.md#lowering).

**C++.** A constructor of the source is a C++ constructor, and `new Tree(…)` is `std::make_shared<Tree>(…)`.
An object only its function and private functions it is passed to use is a variable, `Tree tree(…)` and `Tree& tree`
(#4749, [O0340](../optimizations/O0340-stack-promotion.md)).
A C++ constructor runs before a `std::shared_ptr` owns the object and before the object is one of its
derived class. Where a constructor hands its object on, itself or through a method it calls, or calls a
method a derived class overrides, every class of its hierarchy is made in two steps (#3281):
`Tree::make(…)` makes the object and then calls `construct(…)`, which holds the statements of the source;
a derived class begins with `this->Tree::construct(…)`. The C++ constructor takes a `ply_unmade`, which
only the hierarchy can name. Where the source has members called `make` or `construct`, the two get a suffix.

## Known differences

- .NET evaluates the arguments of a call on `null` before it throws (`callvirt`); the IR and
  JavaScript trap first. The difference is visible only through state a later call of the same
  instance reads, since nothing in the IR catches a trap yet.
- A static field of a class keeps no visibility of its own; both backends write it public.
- A JavaScript field declared without a value and never assigned holds the IR's default (0, false,
  `null`) where JavaScript holds `undefined`.
- Mutable object literals of JavaScript (written after construction) stay refused; they wait for a
  class synthesized from their shape.
- An interface marker `$is_I` and a `protected` member `_m` are visible to a consumer of the
  exported JavaScript class; the translated program cannot observe either.
- Arrays of references (`Shape[]`, `int[][]`, `Shape?[]`) are in the IR since #2568: an element may be
  an object, an array, a list or a reference that may be null. A new array of nullable references
  holds `null`; one of objects or arrays holds no valid element until each is stored, which the
  Kotlin frontend does before the array is read. The C#, C++, Go, JavaScript, JVM, Perl and
  Python backends write them; Rust refuses them by name. The C# frontend gives every element before one is read, too (#4474); the
  dispatch fixtures still pass shapes through parameters of the base class.
- `object` as a static type is refused: a value of any class of the file as `object` waits for the
  common root that generics bring.
