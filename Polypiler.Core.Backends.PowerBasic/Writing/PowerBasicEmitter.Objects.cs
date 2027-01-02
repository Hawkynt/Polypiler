using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.PowerBasic;

public static partial class PowerBasicEmitter {

  /// <summary>The run-time error a field, a method or an array of a reference that names no object raises: Visual Basic's "Object variable not set".</summary>
  public const int NullReferenceError = 91;

  /// <summary>The run-time error a cast to a class the object is no instance of raises: PowerBASIC's "Type mismatch".</summary>
  public const int InvalidCastError = 13;

  private sealed partial class Writer {

    /// <summary>
    /// The objects of one class hierarchy (#2546): a <c>TYPE</c> record of the root holds the type tag
    /// and every field of every class of the hierarchy but the strings, which a PB 3.5 record holds only
    /// with a fixed length and so live in parallel <c>STRING</c> arrays; a shared array of the records,
    /// grown by its allocator, is the pool, and a reference is the <c>LONG</c> index of a record, 0 for
    /// <c>null</c>.
    /// </summary>
    private sealed class Pool(IrClassType root) {

      public IrClassType Root { get; } = root;

      /// <summary>The classes of the hierarchy, in the order of their tags.</summary>
      public List<IrClassType> Classes { get; } = [];

      public string Record { get; set; } = "";

      public string Store { get; set; } = "";

      public string Capacity { get; set; } = "";

      public string Top { get; set; } = "";

      public string Allocator { get; set; } = "";

      public string TagOf { get; set; } = "";

      /// <summary>The members of the record, the tag first.</summary>
      public List<PbVariable> Members { get; } = [];

      /// <summary>The name of a field: a member of the record, or the parallel array of a string.</summary>
      public Dictionary<IrField, (string Name, bool IsString)> Fields { get; } = new(ReferenceEqualityComparer.Instance);

      /// <summary>The bytes of one record.</summary>
      public int Size { get; set; }

    }

    /// <summary>The member of every record that holds the class of the object, its tag.</summary>
    private const string TagMember = "PlyTag";

    /// <summary>The first number of records a pool holds.</summary>
    private const int FirstCapacity = 15;

    /// <summary>The pool of every class of the module that is no exception class.</summary>
    private readonly Dictionary<IrClassType, Pool> _pools = new(ReferenceEqualityComparer.Instance);

    /// <summary>The pools in the order of their roots.</summary>
    private readonly List<Pool> _poolList = [];

    /// <summary>The tag of a class and the last tag of its descendants: the tags of a class and every class below it are one range.</summary>
    private readonly Dictionary<IrClassType, (int First, int Last)> _tags = new(ReferenceEqualityComparer.Instance);

    /// <summary>The pool of the classes that implement an interface, when they share one.</summary>
    private readonly Dictionary<IrInterfaceType, Pool> _interfacePools = new(ReferenceEqualityComparer.Instance);

    /// <summary>The names of the fields some code reads or writes; a record holds no other.</summary>
    private readonly HashSet<string> _touchedFields = new(StringComparer.Ordinal);

    /// <summary>The receiver of every instance method and constructor, which a call has already found to name an object.</summary>
    private readonly HashSet<IrLocal> _selves = [];

    /// <summary>The procedure that dispatches a virtual or interface call, by the method and the type the call is made through.</summary>
    private readonly Dictionary<(IrMethod Method, IrTypeDeclaration Through), PbProcedure> _dispatchers = new();

    /// <summary>
    /// The classes of the module that are objects: every class that is no exception class, no library
    /// class and no record class, and that derives from no library class; and the interfaces whose
    /// classes are all of one hierarchy. Returns the declarations it does not take.
    /// </summary>
    private List<IrTypeDeclaration> ObjectClasses(IEnumerable<IrTypeDeclaration> declarations, IReadOnlyList<IrTypeDeclaration> all, Dictionary<string, IrFunction> functions) {
      var left = new List<IrTypeDeclaration>();
      var classes = new List<IrClassType>();
      foreach (var declaration in declarations) {
        if (declaration is IrClassType type && !type.IsLibrary && !type.IsRecord && type.Lineage.All(ancestor => !ancestor.IsLibrary))
          classes.Add(type);
        else if (declaration is not IrInterfaceType)
          left.Add(declaration);
      }

      foreach (var root in classes.Where(type => type.Base is null)) {
        var pool = new Pool(root);
        this._poolList.Add(pool);
        this.Tag(root, pool, classes);
      }

      foreach (var pool in this._poolList)
        this.Layout(pool);

      foreach (var face in all.OfType<IrInterfaceType>()) {
        var pools = classes.Where(type => type.AllInterfaces.Contains(face)).Select(type => this._pools[type]).Distinct().ToList();
        if (pools.Count == 1)
          this._interfacePools[face] = pools[0];
        else if (pools.Count > 1)
          this.Refuse(TypeUnsupportedDescriptor, $"the interface '{face.Name}' is implemented by classes of {pools.Count} hierarchies, whose objects PowerBASIC profile '{profile.Name}' keeps in different pools");
      }

      foreach (var type in classes)
        foreach (var function in type.Constructors.Select(constructor => constructor.Function).Concat(type.Methods.Where(method => !method.IsStatic).Select(method => method.Function)))
          this._selves.Add(functions[function].Parameters[0]);

      return left;
    }

    /// <summary>Tags a class and, after it, every class that derives from it, in pre-order.</summary>
    private void Tag(IrClassType type, Pool pool, List<IrClassType> classes) {
      pool.Classes.Add(type);
      this._pools[type] = pool;
      var first = pool.Classes.Count;
      foreach (var derived in classes.Where(candidate => ReferenceEquals(candidate.Base, type)))
        this.Tag(derived, pool, classes);
      this._tags[type] = (first, pool.Classes.Count);
    }

    /// <summary>The names of a pool, the members of its record and the arrays of its strings.</summary>
    private void Layout(Pool pool) {
      var stem = PowerBasicNaming.Valid(pool.Root.Name, "Object");
      pool.Record = this.Take("PlyRec" + stem);
      pool.Store = this.Take("PlyObj" + stem);
      pool.Capacity = this.Take("PlyCap" + stem);
      pool.Top = this.Take("PlyTop" + stem);
      pool.Allocator = this.Take("PlyNew" + stem) + "&";
      pool.TagOf = this.Take("PlyTag" + stem) + "%";
      var members = new HashSet<string>(PowerBasicNaming.Reserved, StringComparer.OrdinalIgnoreCase) { TagMember };
      pool.Members.Add(new(TagMember, new("INTEGER")));
      pool.Size = 2;
      foreach (var field in pool.Classes.SelectMany(type => type.Fields).Where(field => this._touchedFields.Contains(field.Name))) {
        // An array field holds a handle of its array, which the IR shares.
        var storage = field.Type.IsArray ? "LONG" : this.StorageOf(field.Type);
        if (storage is null) {
          this.Refuse(TypeUnsupportedDescriptor, $"the field '{field.Name}' of the type '{field.Type}' of the class '{pool.Root.Name}' has no PowerBASIC representation in profile '{profile.Name}'");
          continue;
        }

        if (storage == "STRING") {
          pool.Fields[field] = (this.Take("PlyStr" + stem + PowerBasicNaming.Valid(field.Name, "Field")), true);
          continue;
        }

        var name = PowerBasicNaming.Free(PowerBasicNaming.Valid(field.Name, "field"), members.Contains);
        members.Add(name);
        pool.Fields[field] = (name, false);
        pool.Members.Add(new(name, new(storage)));
        pool.Size += SizeOf(storage);
      }
    }

    /// <summary>The bytes of a value of a PowerBASIC type a record holds.</summary>
    private static int SizeOf(string storage) => storage switch {
      "BYTE" => 1,
      "INTEGER" or "WORD" => 2,
      "LONG" or "DWORD" or "SINGLE" => 4,
      _ => 8
    };

    /// <summary>The pool of a reference type: of its class, or of the classes of its interface; <see langword="null"/> for any other type.</summary>
    private Pool? PoolOf(IrType type) => type.ClassType is { } declared && this._pools.TryGetValue(declared, out var pool) ? pool
      : type.InterfaceType is { } face && this._interfacePools.TryGetValue(face, out var shared) ? shared
      : null;

    /// <summary>Whether a type is a reference to an object of a pool, kept in a <c>LONG</c>.</summary>
    private bool IsObjectType(IrType type) => this.PoolOf(type) is not null;

    /// <summary>
    /// A reference that names an object: the receiver of an instance member as it is, which its call
    /// has checked already, anything else through <c>PlyRef&amp;</c>, which raises error 91 for 0.
    /// </summary>
    private PbExpression Checked(IrExpr target, PbExpression written)
      => target is IrLocalRef { Local: var local } && this._selves.Contains(local) ? written : this.CallHelper(PowerBasicHelpers.Reference, written);

    /// <summary>The place a field of an object is kept: a member of its record, or an element of the array of a string field.</summary>
    private PbExpression FieldPlace(Pool pool, IrField field, PbExpression reference) {
      var (name, isString) = pool.Fields.TryGetValue(field, out var known) ? known : ("PlyMissing", false);
      return isString ? new PbCall(new PbName(name), [reference]) : new PbMember(new PbCall(new PbName(pool.Store), [reference]), name);
    }

    /// <summary>A field of an object: the target evaluated - a call in it first, which may move the pool (#4529) - and checked, then the field read.</summary>
    private PbExpression FieldLoad(IrFieldLoad load, Pool pool) {
      var target = this.Checked(load.Target, this.Settled([load.Target])[0]);
      return this.FieldPlace(pool, load.Field, target);
    }

    /// <summary>The write of a field: the target, then the value, then the check of the target and the store.</summary>
    private void FieldStore(IrFieldStore store, Pool pool) {
      var operands = this.Sequence([store.Target, store.Value]);
      var target = operands[0];
      if (!this.IsHeld(target) && !(store.Target is IrLocalRef { Local: var local } && this._selves.Contains(local)))
        target = this.Kept(store.Target.Type, target);
      var value = store.Field.Type.IsArray ? this.Pooled(store.Value, operands[1]) : operands[1];
      if (!Pure(store.Value) && !this.IsHeld(value))
        value = this.Kept(store.Field.Type.IsArray ? IrType.I32 : store.Value.Type, value);
      this._out.Add(new PbAssign(this.FieldPlace(pool, store.Field, this.Checked(store.Target, target)), value));
    }

    /// <summary>A new object: the arguments, then a zeroed record of its class, then the constructor with it.</summary>
    private PbExpression New(IrNew created, Pool pool) {
      var arguments = this.Sequence(created.Arguments);
      var handle = this.Kept(created.Type, new PbCall(new PbName(pool.Allocator), [new PbInteger(this._tags[created.Type.ClassType!].First)]));
      this._out.Add(new PbCallStatement(this.FunctionName(created.Constructor.Function), [handle, .. this.Passing(created.Constructor.Function, created.Arguments, arguments, 1)]));
      return handle;
    }

    /// <summary>
    /// A call of a method. A static method is a call of its function; an instance method checks its
    /// receiver once it is evaluated, before any argument, then calls the function of the method a
    /// direct or base call names, or the procedure that dispatches a virtual or interface call on the tag.
    /// </summary>
    private (string Procedure, List<PbExpression> Arguments)? MethodCall(IrMethodCall call) {
      if (call.Target is null)
        return (this.FunctionName(call.Method.Function), this.Passing(call.Method.Function, call.Arguments, this.Sequence(call.Arguments), 0));

      if (this.PoolOf(call.Target.Type) is not { } pool) {
        this.Inexpressible($"a call of '{call.Method.Name}' on a {call.Target.Type}");
        return null;
      }

      var receiver = this.Expression(call.Target);
      var checkedReceiver = this.Checked(call.Target, receiver);
      if (!ReferenceEquals(checkedReceiver, receiver))
        receiver = this.Kept(call.Target.Type, checkedReceiver);
      var arguments = this.Sequence(call.Arguments);
      if (call.Kind is IrMethodCallKind.Direct or IrMethodCallKind.Base || !call.Method.IsVirtual && call.Kind != IrMethodCallKind.Interface)
        return (this.FunctionName(call.Method.Function), [receiver, .. this.Passing(call.Method.Function, call.Arguments, arguments, 1)]);

      var through = call.Target.Type.Declaration!;
      var dispatcher = this.Dispatcher(call.Method, through, pool);
      return (dispatcher.Name, [receiver, .. this.Passing(call.Method.Function, call.Arguments, arguments, 1)]);
    }

    /// <summary>
    /// The procedure that runs the method an object's class has for a virtual or interface call: a
    /// <c>SELECT CASE</c> on the tag, each class the call can reach calling its own implementation.
    /// </summary>
    private PbProcedure Dispatcher(IrMethod method, IrTypeDeclaration through, Pool pool) {
      if (this._dispatchers.TryGetValue((method, through), out var known))
        return known;

      var reached = through is IrClassType declared
        ? pool.Classes.Where(type => type.DerivesFrom(declared))
        : pool.Classes.Where(type => through is IrInterfaceType face && type.AllInterfaces.Contains(face));
      var cases = new List<(int Tag, string Function)>();
      foreach (var type in reached.Where(type => !type.IsAbstract)) {
        // An interface method runs the override of the class's implementation of it, as a virtual call of that does.
        var implementation = through is IrInterfaceType ? type.Implementation(method) is { } found ? type.Select(found) : null : type.Select(method);
        if (implementation is { Dispatch: not IrDispatch.Abstract })
          cases.Add((this._tags[type].First, implementation.Function));
      }

      // A verified module holds the function of every method, an abstract one's without a body.
      var signature = this._functionsByName[method.Function];

      var stem = PowerBasicNaming.Valid(method.Name, "Method");
      var name = this.Take("PlyV" + stem) + this.ResultSuffix(signature);
      this._growing.Add(name);
      var self = "self";
      var parameters = new List<PbParameter> { new(true, self, new("LONG")) };
      var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { self };
      foreach (var parameter in signature.Parameters.Skip(1)) {
        var parameterName = PowerBasicNaming.Free(PowerBasicNaming.Valid(parameter.Name, "value"), candidate => names.Contains(candidate) || this._moduleNames.Contains(candidate));
        names.Add(parameterName);
        parameters.Add(this.IsPooled(parameter) ? new(true, parameterName, new("LONG")) : parameter.Type.IsArray ? new(false, parameterName, this.TypeName(parameter.Type)) { IsArray = true } : new(true, parameterName, this.TypeName(parameter.Type)));
      }

      var isFunction = signature.ReturnType.Representation != IrType.Void;
      PbStatement Body(string function) {
        var arguments = parameters.Select(parameter => parameter.IsArray ? new PbArrayArgument(parameter.Name) : (PbExpression)new PbName(parameter.Name)).ToList();
        return isFunction ? new PbAssign(new PbName(name), new PbCall(new PbName(this._functions[function]), arguments)) : new PbCallStatement(this._functions[function], arguments);
      }

      var select = new PbSelect(new PbCall(new PbName(pool.TagOf), [new PbName(self)]),
        [.. cases.GroupBy(entry => entry.Function).Select(group => new PbCase([.. group.Select(entry => new PbCaseClause(new PbInteger(entry.Tag)))], [Body(group.Key)]))],
        [new PbError(new PbInteger(NullReferenceError))]);
      var procedure = new PbProcedure(name, parameters, !isFunction ? null : this.ReturnsPooled(signature.Name) ? new("LONG") : this.TypeName(signature.ReturnType), [select]);
      return this._dispatchers[(method, through)] = procedure;
    }

    /// <summary>Whether a value of a pool is of a class or interface: its tag in the class's range, or one of the tags of the classes of the interface; 0 for <c>null</c> is in none.</summary>
    private PbExpression TypeTest(PbExpression tag, Pool pool, IrType target) {
      var ranges = target.ClassType is { } declared && this._pools.ContainsKey(declared) && ReferenceEquals(this._pools[declared], pool)
        ? [this._tags[declared]]
        : target.InterfaceType is { } face
          ? pool.Classes.Where(type => type.AllInterfaces.Contains(face)).Select(type => (this._tags[type].First, this._tags[type].First)).ToList()
          : new List<(int First, int Last)>();
      if (ranges.Count == 0)
        return new PbInteger(0);

      PbExpression Range((int First, int Last) range) => range.First == range.Last
        ? new PbBinary(tag, "=", new PbInteger(range.First))
        : new PbBinary(new PbBinary(tag, ">=", new PbInteger(range.First)), "AND", new PbBinary(tag, "<=", new PbInteger(range.Last)));
      return ranges.Skip(1).Aggregate(Range(ranges[0]), (test, range) => new PbBinary(test, "OR", Range(range)));
    }

    /// <summary>The objects' expressions: <c>null</c>, a test for it, identity, a new object, a field, a call, a type test and a cast; <see langword="null"/> for any other.</summary>
    private PbExpression? ObjectExpression(IrExpr expression) {
      switch (expression) {
        case IrNull empty when this.IsObjectType(empty.Type):
          return new PbInteger(0);
        case IrIsNull test when this.IsObjectType(test.Value.Type):
          return new PbBinary(this.Expression(test.Value), "=", new PbInteger(0));
        case IrReferenceEquals same when this.IsObjectType(same.Left.Type) || this.IsObjectType(same.Right.Type):
          var operands = this.Sequence([same.Left, same.Right]);
          return new PbBinary(operands[0], "=", operands[1]);
        case IrNew created when this.PoolOf(created.Type) is { } pool:
          return this.New(created, pool);
        case IrFieldLoad load when this.PoolOf(load.Target.Type) is { } pool:
          return this.FieldLoad(load, pool);
        case IrMethodCall call:
          if (this.MethodCall(call) is not var (procedure, arguments))
            return new PbInteger(0);
          return arguments.Count == 0 ? new PbName(procedure) : new PbCall(new PbName(procedure), arguments);
        case IrTypeTest test when this.PoolOf(test.Value.Type) is { } pool:
          // A test of several tags names the value more than once: a call in it runs once.
          var tested = this.Expression(test.Value);
          PbExpression Test(PbExpression reference) => this.TypeTest(new PbCall(new PbName(pool.TagOf), [reference]), pool, test.Target);
          return Test(tested) is PbBinary { Operator: "AND" or "OR" } && this.MayMove(tested) ? Test(this.Kept(test.Value.Type, tested)) : Test(tested);
        case IrCast cast when this.PoolOf(cast.Value.Type) is { } pool && this.IsObjectType(cast.Type):
          return this.Cast(cast, pool);
        case IrAsCast cast when this.PoolOf(cast.Value.Type) is { } pool && this.IsObjectType(cast.Type):
          var value = this.Kept(cast.Value.Type, this.Expression(cast.Value));
          this._out.Add(new PbIf([new(new PbUnary("NOT", this.TypeTest(new PbCall(new PbName(pool.TagOf), [value]), pool, cast.Type)), [new PbAssign(value, new PbInteger(0))])], null));
          return value;
        default:
          return null;
      }
    }

    /// <summary>A cast of a reference: as it is up the hierarchy; down it, error 13 for an object of no class of the target, <c>null</c> passing.</summary>
    private PbExpression Cast(IrCast cast, Pool pool) {
      var value = this.Expression(cast.Value);
      var source = cast.Value.Type.ClassType;
      if (cast.Type.ClassType is { } target && source is not null && source.DerivesFrom(target)
        || cast.Type.InterfaceType is { } face && source is not null && source.AllInterfaces.Contains(face))
        return value;

      var held = this.IsHeld(value) ? value : this.Kept(cast.Value.Type, value);
      var tag = this.Kept(IrType.I16, new PbCall(new PbName(pool.TagOf), [held]));
      this._out.Add(new PbIf([new(new PbBinary(new PbBinary(tag, "<>", new PbInteger(0)), "AND", new PbUnary("NOT", this.TypeTest(tag, pool, cast.Type))), [new PbError(new PbInteger(InvalidCastError))])], null));
      return held;
    }

    /// <summary>The statements of objects: the write of a field and a call of a method whose result is dropped; <see langword="false"/> for any other.</summary>
    private bool ObjectStatement(IrStmt statement) {
      switch (statement) {
        case IrFieldStore store when this.PoolOf(store.Target.Type) is { } pool:
          this.FieldStore(store, pool);
          return true;
        case IrExprStmt { Expression: IrMethodCall call }:
          if (this.MethodCall(call) is not var (procedure, arguments))
            return true;
          if (call.Type.Representation == IrType.Void)
            this._out.Add(new PbCallStatement(procedure, arguments));
          else
            this._out.Add(new PbAssign(new PbName(this.Temporary(call.Type, "discard")), arguments.Count == 0 ? new PbName(procedure) : new PbCall(new PbName(procedure), arguments)));
          return true;
        default:
          return false;
      }
    }

    /// <summary>The declarations of the pools: each record, its store, capacity and top, and the arrays of its strings.</summary>
    private IEnumerable<PbDeclaration> PoolDeclarations() {
      foreach (var pool in this._poolList) {
        yield return new PbRecord(pool.Record, false, pool.Members);
        yield return new PbShared(new(pool.Store, new(pool.Record)) { IsArray = true });
        foreach (var (name, _) in pool.Fields.Values.Where(field => field.IsString))
          yield return new PbShared(new(name, new("STRING")) { IsArray = true });
        yield return new PbShared(new(pool.Capacity, new("LONG")));
        yield return new PbShared(new(pool.Top, new("LONG")));
      }
    }

    /// <summary>
    /// The procedures of the pools: an allocator that takes the next record, the first time
    /// dimensioning the store and later doubling it with <c>REDIM PRESERVE</c>, which zeroes what it
    /// adds, up to what one 64 KiB array holds; and the tag of a reference, 0 for <c>null</c>. Then the
    /// dispatchers the calls asked for.
    /// </summary>
    private IEnumerable<PbProcedure> PoolProcedures() {
      foreach (var pool in this._poolList) {
        var (top, capacity) = (new PbName(pool.Top), new PbName(pool.Capacity));
        var arrays = new[] { pool.Store }.Concat(pool.Fields.Values.Where(field => field.IsString).Select(field => field.Name)).ToList();
        var limit = 65535 / pool.Size - 1;
        var bounds = new PbBounds(new PbInteger(0), capacity);
        yield return new PbProcedure(pool.Allocator, [new(true, "tag", new("INTEGER"))], new("LONG"), [
          new PbAssign(top, new PbBinary(top, "+", new PbInteger(1))),
          new PbIf([new(new PbBinary(top, ">", capacity), [
            new PbIf([new(new PbBinary(capacity, "=", new PbInteger(0)), [
              new PbAssign(capacity, new PbInteger(Math.Min(FirstCapacity, limit))),
              .. arrays.Select(array => new PbReDim(new PbName(array), bounds))
            ])], [
              new PbAssign(capacity, new PbBinary(new PbBinary(capacity, "*", new PbInteger(2)), "+", new PbInteger(1))),
              new PbIf([new(new PbBinary(capacity, ">", new PbInteger(limit)), [new PbAssign(capacity, new PbInteger(limit))])], null),
              new PbIf([new(new PbBinary(top, ">", capacity), [new PbError(new PbInteger(7))])], null),
              .. arrays.Select(array => new PbReDim(new PbName(array), bounds) { Preserve = true })
            ])
          ])], null),
          new PbAssign(new PbMember(new PbCall(new PbName(pool.Store), [top]), TagMember), new PbName("tag")),
          // A string field nothing has set yet is null, not empty.
          .. pool.Fields.Values.Where(field => field.IsString && this._nullStrings).Select(field => new PbAssign(new PbCall(new PbName(field.Name), [top]), NullText)),
          new PbAssign(new PbName(pool.Allocator), top)
        ]) { IsHelper = true };
        yield return new PbProcedure(pool.TagOf, [new(true, "h", new("LONG"))], new("INTEGER"), [
          new PbIf([new(new PbName("h"), [new PbAssign(new PbName(pool.TagOf), new PbMember(new PbCall(new PbName(pool.Store), [new PbName("h")]), TagMember))])], null)
        ]) { IsHelper = true };
      }

      foreach (var dispatcher in this._dispatchers.Values)
        yield return dispatcher with { IsHelper = true };
    }

  }

}
