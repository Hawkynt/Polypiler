using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Resolution;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// The special methods Python calls on its own (#1946): <c>__str__</c> and <c>__repr__</c> for the
/// text of an object, the rich comparisons with their reflected methods and <c>NotImplemented</c>,
/// <c>__bool__</c> before <c>__len__</c> for its truth, <c>__contains__</c> and <c>__iter__</c> for
/// membership and iteration, and <c>__hash__</c>, each as the Python Language Reference's data model
/// (3.3.1, 3.3.7) and its comparisons (6.10.1, 6.10.2) run them. A method of the class an object is
/// declared of is called by the class of the object; a method only classes below it define is reached
/// by testing which of them the object is of, the default of <c>object</c> standing for the rest.
/// </summary>
internal sealed partial class FunctionLowering {

  /// <summary>The method of each rich comparison, by the comparison's operator.</summary>
  private static readonly Dictionary<string, string> _richMethods = new() {
    ["Eq"] = "__eq__", ["NotEq"] = "__ne__", ["Lt"] = "__lt__", ["LtE"] = "__le__", ["Gt"] = "__gt__", ["GtE"] = "__ge__"
  };

  /// <summary>The optional truth value a rich comparison gives: none where it declines with <c>NotImplemented</c>.</summary>
  private static readonly IrType _declinable = IrType.Optional(IrType.Bool);

  /// <summary>The classes below a class that define a method none between them defines: an object of any of them runs its own.</summary>
  private static List<ClassModel> Definers(ClassModel declared, string name) {
    var found = new List<ClassModel>();
    void Visit(ClassModel type) {
      foreach (var below in type.Subclasses)
        if (below.Methods.ContainsKey(name))
          found.Add(below);
        else
          Visit(below);
    }

    Visit(declared);
    return found;
  }

  /// <summary>The classes below a class, the deepest first.</summary>
  private static List<ClassModel> Below(ClassModel declared) {
    var found = new List<ClassModel>();
    void Visit(ClassModel type) {
      foreach (var below in type.Subclasses) {
        Visit(below);
        found.Add(below);
      }
    }

    Visit(declared);
    return found;
  }

  /// <summary>Whether an object of a class may run a special method only classes below it define: then the object is tested, and needs to be held.</summary>
  private static bool Chained(ClassModel declared, string name) => declared.Method(name) is null && Definers(declared, name).Count > 0;

  /// <summary>A method called on an object by the class of the object.</summary>
  private static IrMethodCall Invoke(FunctionModel method, IrExpr receiver, params IReadOnlyList<IrExpr> arguments)
    => MethodCall(PyTypes.Ir(method.Returns), method.Owner!.IrMethods[method.Name], receiver, arguments, false);

  /// <summary>
  /// A special method of an object held in a variable: the one of its class or a base, else that of the
  /// class below it the object is of, else the fallback for an object of a class without one.
  /// </summary>
  private static IrExpr Dispatch(IrExpr receiver, ClassModel declared, string name, System.Func<FunctionModel, IrExpr, IrExpr> call, System.Func<IrExpr> fallback)
    => declared.Method(name) is { } method ? call(method, receiver)
      : Definers(declared, name).Aggregate(fallback(), (rest, below) => Choose(new IrTypeTest(receiver, below.Reference), call(below.Methods[name], new IrCast(below.Reference, receiver)), rest));

  /// <summary>The name of a class for the functions made for it, unique in the import.</summary>
  private string Named(ClassModel type) => this._context.ClassModules[type].Replace('.', '_') + "_" + type.Name;

  /// <summary>A function of the module the lowering makes once per key, called with the arguments given.</summary>
  private IrCall Made(string key, IrType result, IReadOnlyList<IrLocal> parameters, IReadOnlyList<IrLocal> locals, System.Func<IrBlock> body, params IReadOnlyList<IrExpr> arguments) {
    if (!this._context.Specials.Contains(key)) {
      this._context.Specials.Add(key);
      // The body first: it may add to the locals the function declares.
      var block = body();
      this._context.Made.Add(new IrFunction(key, false, result, parameters, locals, block));
    }

    return new IrCall(key, result, arguments);
  }

  /// <summary>
  /// The text of an object (#1946): <c>repr</c> by <c>__repr__</c>; <c>str</c> by <c>__str__</c>, which is
  /// <c>__repr__</c> for a class without one. The default <c>repr</c> shows where the object lies, which no
  /// two runs share, and is refused.
  /// </summary>
  private IrExpr ObjectText(PyNode at, IrExpr value, ClassModel type, bool repr) {
    var shown = type.Method("__repr__");
    if (!repr && type.Method("__str__") is { } str)
      return Invoke(str, value);

    if (shown is null)
      throw this.Unsupported(at, $"{(repr ? "repr" : "str")}() of an object of {type.Name}, whose class defines no __repr__ and whose default text shows where it lies,");

    if (repr || !Chained(type, "__str__"))
      return Invoke(shown, value);

    var self = new IrLocal("self", type.Reference);
    return this.Made($"PyStr_{this.Named(type)}", IrType.String, [self], [], () => Block(Return(Dispatch(Ref(self), type, "__str__", (method, receiver) => Invoke(method, receiver), () => Invoke(shown, Ref(self))))), value);
  }

  /// <summary>The truth of an object (#1946): its <c>__bool__</c>, else whether its <c>__len__</c> is not 0, else true.</summary>
  private IrExpr ObjectTruth(IrExpr value, ClassModel type) {
    if (type.Method("__bool__") is { } truth)
      return Invoke(truth, value);

    var self = new IrLocal("self", type.Reference);
    IrExpr Length() => Dispatch(Ref(self), type, "__len__", (method, receiver) => Binary(IrBinaryOp.NotEqual, Invoke(method, receiver), Big(0)), () => Bool(true));
    return this.Made($"PyBool_{this.Named(type)}", IrType.Bool, [self], [], () => Block(Return(Dispatch(Ref(self), type, "__bool__", (method, receiver) => Invoke(method, receiver), Length))), value);
  }

  /// <summary>Whether the truth of an object takes a special method a class below its own defines, or its own <c>__bool__</c>.</summary>
  private static bool TruthBySpecial(ClassModel type)
    => type.Kind == ClassKind.Plain && (type.Method("__bool__") is not null || Chained(type, "__bool__") || Chained(type, "__len__"));

  /// <summary>
  /// The iterator of an object (#1946): what its <c>__iter__</c> gives. The typing gives an element only
  /// to an object of a plain class with <c>__iter__</c>, and refuses the iteration of any other.
  /// </summary>
  private static IrExpr ObjectIterator(IrExpr value, ClassModel type) => Invoke(type.Method("__iter__")!, value);

  /// <summary>
  /// <c>x in obj</c> of an object (#1946): its <c>__contains__</c>, else whether an element its
  /// <c>__iter__</c> gives is <c>x</c> or equals it.
  /// </summary>
  private IrExpr ObjectMembership(PyNode node, (IrExpr Value, PyType Type) element, IrExpr container, ClassModel type) {
    if (type.Method("__contains__") is { } contains)
      return this.Effect(Invoke(contains, container, this.Coerce(element, contains.Arguments.First().Type, node)));

    if (Chained(type, "__contains__") || type.Method("__iter__") is not { Returns.Kind: PyKind.Iterator } iterate)
      throw this.Unsupported(node, $"in of an object of {type.Name}, whose class defines neither __contains__ nor __iter__ for every object,");

    var item = iterate.Returns.Element!;
    var (self, probe, each) = (new IrLocal("self", type.Reference), new IrLocal("x", PyTypes.Ir(item)), new IrLocal("item", PyTypes.Ir(item)));
    var probed = this.Coerce(element, item, node);
    return this.Effect(this.Made($"PyIn_{this.Named(type)}", IrType.Bool, [self, probe], [], () => {
      var equal = IrLambda.Of([each], IrType.Bool, [], Block(Return(this.ElementEquality(node, Ref(each), Ref(probe), item))));
      return Block(Return(new IrSequence(IrSequenceOp.AnyWhere, IrType.Bool, [Invoke(iterate, Ref(self)), equal])));
    }, container, probed));
  }

  /// <summary>
  /// A rich comparison of two objects of one hierarchy (#1946), as the data model runs it: the method of
  /// the left operand, then the reflected method of the right - the right first where its class is a
  /// proper subclass of the left's - each declining with <c>NotImplemented</c>; when both decline,
  /// <c>==</c> is identity, <c>!=</c> its negation and an ordering raises <c>TypeError</c>.
  /// </summary>
  private IrExpr Rich(PyNode node, string op, IrExpr left, ClassModel leftClass, IrExpr right, ClassModel rightClass) {
    if (leftClass.Lineage.Last() != rightClass.Lineage.Last())
      throw this.Unsupported(node, $"{_symbols[op]} of objects of {leftClass.Name} and {rightClass.Name}, which share no class,");

    var method = _richMethods[op];
    var reflected = ClassCollector.Reflected[method];
    // A comparison of objects of a class with neither method nor any below it is the default: identity, or TypeError for an ordering.
    if (op is "Eq" or "NotEq" && !Defines(leftClass, method) && !Defines(rightClass, reflected) && !Defines(leftClass, "__eq__") && !Defines(rightClass, "__eq__")) {
      var same = new IrReferenceEquals(left, right);
      return op == "Eq" ? same : Not(same);
    }

    if (op is not ("Eq" or "NotEq") && !Defines(leftClass, method) && !Defines(rightClass, reflected))
      throw this.Unsupported(node, $"{_symbols[op]} of objects of {leftClass.Name} and {rightClass.Name}, which define neither {method} nor {reflected} and raise TypeError,");

    var (v, w, r) = (new IrLocal("v", leftClass.Reference), new IrLocal("w", rightClass.Reference), new IrLocal("r", _declinable));
    var locals = new List<IrLocal>();
    return this.Made($"PyRich_{this.Named(leftClass)}_{this.Named(rightClass)}_{op}", IrType.Bool, [v, w], locals, () => {
      var forward = this.Slot(node, Ref(v), leftClass, method, Ref(w), rightClass);
      var backward = this.Slot(node, Ref(w), rightClass, reflected, Ref(v), leftClass);
      IrStmt last = op switch {
        "Eq" => Return(new IrReferenceEquals(Ref(v), Ref(w))),
        "NotEq" => Return(Not(new IrReferenceEquals(Ref(v), Ref(w)))),
        _ => new IrThrow(new IrNew(IrType.Object(IrExceptionClass.InvalidCastException), IrExceptionClass.Constructor(IrExceptionClass.InvalidCastException, 1), [Intrinsic(IrIntrinsicOp.StrConcat, IrType.String,
          new IrStrConst($"'{_symbols[op]}' not supported between instances of '"), ClassName(Ref(v), leftClass), new IrStrConst("' and '"), ClassName(Ref(w), rightClass), new IrStrConst("'"))]))
      };

      var held = false;
      List<IrStmt> Tried(params IrExpr?[] slots) {
        var tried = new List<IrStmt>();
        foreach (var slot in slots.OfType<IrExpr>()) {
          // A method that never declines answers: nothing after it runs.
          if (slot is IrSome always) {
            tried.Add(Return(always.Value));
            return tried;
          }

          held = true;
          tried.Add(Assign(r, slot));
          tried.Add(If(Not(new IrIsNone(Ref(r))), Return(new IrUnwrap(Ref(r)))));
        }

        tried.Add(last);
        return tried;
      }

      var first = ReflectedFirst(Ref(v), leftClass, Ref(w), rightClass);
      List<IrStmt> body = first is null ? Tried(forward, backward) : [new IrIf(first, Block(Tried(backward, forward)), Block(Tried(forward, backward)))];
      // The answer of a side that may decline is held where that side is asked: only then is there one to hold.
      if (held) {
        locals.Add(r);
        body.Insert(0, new IrDeclare(r, new IrNone(_declinable)));
      }

      return Block(body);
    }, left, right);
  }

  /// <summary>Whether an object of a class can run a method: its class or a base defines it, or a class below.</summary>
  private static bool Defines(ClassModel type, string name) => type.Method(name) is not null || Definers(type, name).Count > 0;

  /// <summary>
  /// One side of a rich comparison: the optional truth value the method of the object's class gives
  /// for the other operand, <see langword="null"/> where no class the object can be of has one and the
  /// default declines; an answer wrapped as it is where the method never declines.
  /// </summary>
  private IrExpr? Slot(PyNode node, IrExpr self, ClassModel type, string name, IrExpr other, ClassModel otherClass) {
    IrExpr Call(FunctionModel method, IrExpr receiver) {
      if (method.Arguments.First().Type is not { Kind: PyKind.Object, Class: { } taken } || !otherClass.DerivesFrom(taken))
        throw this.Unsupported(node, $"{method.Qualified} of an object of {otherClass.Name}, which it does not take,");

      var answer = Invoke(method, receiver, other);
      return method.Returns.Kind == PyKind.Optional ? answer : new IrSome(answer);
    }

    if (type.Method(name) is { } own)
      return Call(own, self);

    var definers = Definers(type, name);
    var fallback = name switch {
      // object.__eq__: true for the object itself, else declined.
      "__eq__" => Choose(new IrReferenceEquals(self, other), new IrSome(Bool(true)), new IrNone(_declinable)),
      // object.__ne__: the negation of what __eq__ answers, declined where it declines.
      "__ne__" when Defines(type, "__eq__") => this.Negated(node, self, type, other, otherClass),
      _ => null
    };
    return definers.Count == 0 ? fallback
      : definers.Aggregate(fallback ?? new IrNone(_declinable), (rest, below) => Choose(new IrTypeTest(self, below.Reference), Call(below.Methods[name], new IrCast(below.Reference, self)), rest));
  }

  /// <summary><c>object.__ne__</c> of a class with <c>__eq__</c>: the negation of what <c>__eq__</c> answers, declined where it declines.</summary>
  private IrExpr Negated(PyNode node, IrExpr self, ClassModel type, IrExpr other, ClassModel otherClass) {
    var (v, w, e) = (new IrLocal("v", type.Reference), new IrLocal("w", otherClass.Reference), new IrLocal("e", _declinable));
    return this.Made($"PyNe_{this.Named(type)}_{this.Named(otherClass)}", _declinable, [v, w], [e], () => Block(
      new IrDeclare(e, this.Slot(node, Ref(v), type, "__eq__", Ref(w), otherClass)!),
      Return(Choose(new IrIsNone(Ref(e)), new IrNone(_declinable), new IrSome(Not(new IrUnwrap(Ref(e))))))), self, other);
  }

  /// <summary>
  /// Whether the class of the right operand is a proper subclass of the left's: the class of the left is
  /// one with subclasses, and the right is of one of them. <see langword="null"/> where no class can be.
  /// </summary>
  private static IrExpr? ReflectedFirst(IrExpr left, ClassModel leftClass, IrExpr right, ClassModel rightClass) {
    IrExpr? any = null;
    foreach (var type in Below(leftClass).Prepend(leftClass).Where(type => type.Subclasses.Count > 0)) {
      IrExpr exactly = type.Subclasses.Select(below => (IrExpr)Not(new IrTypeTest(left, below.Reference)))
        .Aggregate(type == leftClass ? Bool(true) : (IrExpr)new IrTypeTest(left, type.Reference), (all, next) => Binary(IrBinaryOp.LogicalAnd, all, next));
      var under = type.Subclasses.Where(below => below.DerivesFrom(rightClass) || rightClass.DerivesFrom(below) || below == rightClass)
        .Select(below => (IrExpr)new IrTypeTest(right, below.Reference)).ToList();
      if (under.Count == 0)
        continue;

      var test = Binary(IrBinaryOp.LogicalAnd, exactly, under.Aggregate((one, other) => Binary(IrBinaryOp.LogicalOr, one, other)));
      any = any is null ? test : Binary(IrBinaryOp.LogicalOr, any, test);
    }

    return any;
  }

  /// <summary>The name of the class of an object, by testing the classes below the one it is declared of, the deepest first.</summary>
  private static IrExpr ClassName(IrExpr value, ClassModel declared)
    => Enumerable.Reverse(Below(declared)).Aggregate((IrExpr)new IrStrConst(declared.Name), (rest, below) => Choose(new IrTypeTest(value, below.Reference), new IrStrConst(below.Name), rest));

  /// <summary>
  /// <c>hash(x)</c> (#1946) where CPython's answer is the same in every run: of an <c>int</c> and a
  /// <c>bool</c> the value modulo 2**61 - 1 with its sign, of a tuple of those CPython 3.8's xxHash-based
  /// combination of its items' hashes, of an object what its <c>__hash__</c> gives, reduced as
  /// <c>hash()</c> reduces it. A str is hashed with a key chosen per run, an object without
  /// <c>__hash__</c> by where it lies: both are refused.
  /// </summary>
  private IrExpr Hash(PyNode at, (IrExpr Value, PyType Type) value) {
    switch (value.Type.Kind) {
      case PyKind.Int or PyKind.Bool or PyKind.Tuple:
        return this.Effect(this.HashOf(at, value.Value, value.Type));
      case PyKind.Object when value.Type.Class is { Kind: ClassKind.Plain or ClassKind.NamedTuple } type:
        // A named tuple hashes as the tuple of its fields, which is hashed here where they are ints and bools; a str CPython hashes differently in every run (#2109).
        if (type.Kind == ClassKind.NamedTuple && type.Method("__hash__") is null)
          throw this.Unsupported(at, $"hash() of an object of {type.Name}, {type.FieldTypes}, a tuple of other items than ints and bools, which CPython hashes differently in every run or not at all,");

        if (type.Method("__hash__") is not { } hash || Below(type).Prepend(type).Any(below => below.Methods.ContainsKey("__eq__") && !below.Methods.ContainsKey("__hash__")))
          throw this.Unsupported(at, $"hash() of an object of {type.Name}, whose class or a class below it defines no __hash__ or __eq__ without one,");

        var reduced = new IrLocal("h", IrType.BigInt);
        var reduce = this.Made("PyHashReduce", IrType.BigInt, [reduced], [], () => Block(
          // A result an i64 holds stays, -1 becoming -2; any other is hashed as an int.
          If(Binary(IrBinaryOp.LogicalAnd, Binary(IrBinaryOp.GreaterOrEqual, Ref(reduced), Big(long.MinValue)), Binary(IrBinaryOp.LessOrEqual, Ref(reduced), Big(long.MaxValue))),
            Return(Choose(Equal(Ref(reduced), Big(-1)), Big(-2), Ref(reduced)))),
          Return(this.HashOf(at, Ref(reduced), PyType.Int))), Invoke(hash, value.Value));
        return this.Effect(reduce);
      default:
        throw this.Unsupported(at, $"hash() of a value of the type {value.Type}, which CPython hashes differently in every run or not at all,");
    }
  }

  /// <summary>The hash of an <c>int</c>, a <c>bool</c> or a tuple of them, as a Python <c>int</c>.</summary>
  private IrExpr HashOf(PyNode at, IrExpr value, PyType type) {
    switch (type.Kind) {
      case PyKind.Bool:
        return Choose(value, Big(1), Big(0));
      case PyKind.Int:
        var (x, magnitude) = (new IrLocal("x", IrType.BigInt), new IrLocal("m", IrType.BigInt));
        var modulus = (System.Numerics.BigInteger.One << 61) - 1;
        return this.Made("PyHashInt", IrType.BigInt, [x], [magnitude], () => Block(
          new IrDeclare(magnitude, Binary(IrBinaryOp.Remainder, Choose(Binary(IrBinaryOp.Less, Ref(x), Big(0)), new IrUnary(IrUnaryOp.Negate, Ref(x)), Ref(x)), Big(modulus))),
          If(Binary(IrBinaryOp.Less, Ref(x), Big(0)), Return(Choose(Equal(Ref(magnitude), Big(1)), Big(-2), new IrUnary(IrUnaryOp.Negate, Ref(magnitude))))),
          Return(Ref(magnitude))), Fit(value, IrType.BigInt));
      case PyKind.Tuple when type.Items.All(item => item.Kind is PyKind.Int or PyKind.Bool or PyKind.Tuple):
        return this.TupleHash(at, value, type);
      default:
        throw this.Unsupported(at, $"hash() of a value of the type {type}, which CPython hashes differently in every run or not at all,");
    }
  }

  /// <summary>
  /// The hash of a tuple: CPython's <c>tuplehash</c> (Objects/tupleobject.c, since 3.8), an xxHash round per
  /// item over its hash in 64 bits; its primes and the length salt are CPython's.
  /// </summary>
  private IrExpr TupleHash(PyNode at, IrExpr value, PyType type) {
    const ulong prime1 = 11400714785074694791UL, prime2 = 14029467366897019727UL, prime5 = 2870177450012600261UL;
    var irType = PyTypes.Ir(type);
    var (tuple, acc) = (new IrLocal("t", irType), new IrLocal("acc", IrType.U64));
    var key = "PyHashTuple_" + Named(type);
    return this.Made(key, IrType.BigInt, [tuple], [acc], () => {
      var body = new List<IrStmt> { new IrDeclare(acc, UInt(prime5)) };
      var fields = irType.Declaration!.Fields;
      for (var index = 0; index < fields.Count; ++index) {
        var item = type.Items[index];
        var lane = Convert(IrType.U64, Convert(IrType.I64, this.HashOf(at, item.Kind == PyKind.Int ? Exact(new IrFieldLoad(Ref(tuple), fields[index])) : new IrFieldLoad(Ref(tuple), fields[index]), item)));
        body.Add(Assign(acc, Binary(IrBinaryOp.Add, Ref(acc), Binary(IrBinaryOp.Multiply, lane, UInt(prime2)))));
        body.Add(Assign(acc, Intrinsic(IrIntrinsicOp.RotateLeft, IrType.U64, Ref(acc), Int32(31))));
        body.Add(Assign(acc, Binary(IrBinaryOp.Multiply, Ref(acc), UInt(prime1))));
      }

      body.Add(Assign(acc, Binary(IrBinaryOp.Add, Ref(acc), UInt((ulong)fields.Count ^ (prime5 ^ 3527539UL)))));
      body.Add(Return(Choose(Equal(Ref(acc), UInt(ulong.MaxValue)), Big(1546275796), Exact(Convert(IrType.I64, Ref(acc))))));
      return Block(body);
    }, value);
  }

}
