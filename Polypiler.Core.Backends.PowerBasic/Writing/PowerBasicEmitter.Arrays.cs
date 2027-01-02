using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.PowerBasic;

public static partial class PowerBasicEmitter {

  private sealed partial class Writer {

    // Arrays the IR shares (#2546). PowerBASIC copies an array where the IR shares it, so an array that a
    // field holds, a list holds, that is assigned from another array, returned from a place, null or
    // compared by identity is a handle into the stores of the lists instead: a sequence whose count is
    // its length. Which arrays those are is one union over the places an array flows between - locals,
    // parameters, fields, the results of functions and the elements of lists - so that every place an
    // array can reach agrees on how it is kept. Every other array stays a native PowerBASIC array.

    /// <summary>The representative of each place an array flows through.</summary>
    private readonly Dictionary<object, object> _arrayParents = new(ReferenceEqualityComparer.Instance);

    /// <summary>The places whose arrays must be handles.</summary>
    private readonly HashSet<object> _arraySeeds = new(ReferenceEqualityComparer.Instance);

    /// <summary>The representatives of the places that are handles, once the union is complete.</summary>
    private readonly HashSet<object> _pooledArrays = new(ReferenceEqualityComparer.Instance);

    /// <summary>The place of the result of each function, by its name.</summary>
    private readonly Dictionary<string, object> _resultPlaces = new(System.StringComparer.Ordinal);

    /// <summary>The place of the elements of the lists of each array type.</summary>
    private readonly Dictionary<IrType, object> _elementPlaces = [];

    /// <summary>
    /// The place of the arrays of each type that cross a function value's signature (#3781), as a parameter or a
    /// result: handles, one place per type, since a call reaches whichever function the value turns out to be.
    /// </summary>
    private readonly Dictionary<IrType, object> _crossedPlaces = [];

    /// <summary>The places whose arrays' elements the module writes; their representatives, once the union is complete.</summary>
    private readonly HashSet<object> _writtenArrays = new(ReferenceEqualityComparer.Instance);

    /// <summary>The globals whose elements the module writes through their name.</summary>
    private readonly HashSet<IrGlobal> _writtenGlobals = [];

    /// <summary>
    /// The public name of each public function whose arrays are handles inside, by its name in the IR:
    /// the procedure of that name takes and returns native arrays and calls the one that does the work.
    /// </summary>
    private readonly Dictionary<string, string> _boundaries = new(System.StringComparer.Ordinal);

    private object FindArray(object place) {
      if (!this._arrayParents.TryGetValue(place, out var parent)) {
        this._arrayParents[place] = place;
        return place;
      }

      if (ReferenceEquals(parent, place))
        return place;
      var root = this.FindArray(parent);
      this._arrayParents[place] = root;
      return root;
    }

    private void UniteArrays(object first, object second) {
      var (a, b) = (this.FindArray(first), this.FindArray(second));
      if (!ReferenceEquals(a, b))
        this._arrayParents[a] = b;
    }

    private object ResultPlace(string function) => this._resultPlaces.TryGetValue(function, out var known) ? known : this._resultPlaces[function] = new object();

    private object ElementPlace(IrType array) => this._elementPlaces.TryGetValue(array, out var known) ? known : this._elementPlaces[array] = new object();

    private object CrossedPlace(IrType array) {
      if (this._crossedPlaces.TryGetValue(array, out var known))
        return known;

      var place = this._crossedPlaces[array] = new object();
      this._arraySeeds.Add(place);
      return place;
    }

    /// <summary>The place an array value comes from; <see langword="null"/> for a new array, a table or a global, which are no handles of their own.</summary>
    private object? ArrayPlaceOf(IrExpr value) {
      switch (value) {
        case IrLocalRef reference:
          return reference.Local;
        case IrFieldLoad load:
          return load.Field;
        case IrCall call:
          return this.ResultPlace(call.Function);
        case IrMethodCall call:
          return this.ResultPlace(call.Method.Function);
        case IrCollection { Op: IrCollectionOp.ListGet } get:
          return this.ElementPlace(get.Type);
        case IrInvoke invoke when this.IsClosureCall(invoke):
          return this.CrossedPlace(invoke.Type);
        case IrNull:
          var none = new object();
          this._arraySeeds.Add(none);
          return none;
        case IrConditional choice when this.ArrayPlaceOf(choice.WhenTrue) is { } first:
          if (this.ArrayPlaceOf(choice.WhenFalse) is { } second)
            this.UniteArrays(first, second);
          return first;
        case IrConditional choice:
          return this.ArrayPlaceOf(choice.WhenFalse);
        default:
          return null;
      }
    }

    /// <summary>Whether an array value is read from a place that keeps it, so that a copy of it would share it: a variable, a field or an element, or a choice of one.</summary>
    private static bool IsArrayPlace(IrExpr value) => value is IrLocalRef or IrFieldLoad or IrCollection { Op: IrCollectionOp.ListGet }
      || value is IrConditional choice && (IsArrayPlace(choice.WhenTrue) || IsArrayPlace(choice.WhenFalse));

    /// <summary>An array flowing into a place: the two unite, and a value read from another place makes them handles.</summary>
    private void FlowArray(object place, IrExpr value, bool shares) {
      if (this.ArrayPlaceOf(value) is not { } source)
        return;

      this.UniteArrays(place, source);
      if (shares)
        this._arraySeeds.Add(place);
    }

    /// <summary>Finds the arrays of a module the IR shares, before any function is named or written.</summary>
    private void ShareArrays(IrModule module) {
      var functions = module.Functions.ToDictionary(function => function.Name, System.StringComparer.Ordinal);
      void Arguments(string function, IReadOnlyList<IrExpr> arguments, int skip) {
        if (!functions.TryGetValue(function, out var called))
          return;
        for (var index = 0; index < arguments.Count && index + skip < called.Parameters.Count; ++index)
          if (arguments[index].Type.IsArray)
            this.FlowArray(called.Parameters[index + skip], arguments[index], false);
      }

      // A virtual or interface call reaches every implementation: their parameters and results are one place each.
      // A verified module holds the function of every method, an abstract one's without a body.
      void Same(string first, string second) {
        var (a, b) = (functions[first], functions[second]);
        if (a.ReturnType.IsArray && b.ReturnType.IsArray)
          this.UniteArrays(this.ResultPlace(first), this.ResultPlace(second));
        foreach (var (left, right) in a.Parameters.Zip(b.Parameters))
          if (left.Type.IsArray && right.Type.IsArray)
            this.UniteArrays(left, right);
      }

      foreach (var type in module.Types.OfType<IrClassType>()) {
        foreach (var method in type.Methods) {
          if (!ReferenceEquals(method.Root, method))
            Same(method.Function, method.Root.Function);
          foreach (var member in method.Implements)
            Same(method.Function, member.Function);
        }

        foreach (var field in type.Fields.Where(field => field.Type.IsArray))
          this._arraySeeds.Add(field);
        // A method's array is a handle out of it: the array of a field, mostly, which the IR shares.
        // A verified module holds the function of every method, an abstract one's without a body.
        foreach (var member in type.Functions.Where(member => functions[member].ReturnType.IsArray))
          this._arraySeeds.Add(this.ResultPlace(member));
      }

      // The caller procedure of a function value takes and returns an array as the LONG of its handle (#3781).
      foreach (var target in this._sites.Values.Select(this.TargetOf).OfType<string>()) {
        if (!functions.TryGetValue(target, out var called))
          continue;
        foreach (var parameter in called.Parameters.Where(parameter => parameter.Type.IsArray))
          this.UniteArrays(parameter, this.CrossedPlace(parameter.Type));
        if (called.ReturnType.IsArray)
          this.UniteArrays(this.ResultPlace(target), this.CrossedPlace(called.ReturnType));
      }

      foreach (var function in module.Functions) {
        foreach (var statement in AllStatements(function.Body)) {
          switch (statement) {
            case IrDeclare { Initializer: { } value } declare when declare.Local.Type.IsArray:
              this.FlowArray(declare.Local, value, IsArrayPlace(value));
              break;
            case IrAssign assign when assign.Local.Type.IsArray:
              this.FlowArray(assign.Local, assign.Value, IsArrayPlace(assign.Value));
              break;
            case IrFieldStore store when store.Field.Type.IsArray:
              this.FlowArray(store.Field, store.Value, true);
              break;
            case IrReturn { Value: { } value } when value.Type.IsArray:
              // A result read from a parameter, a field or an element is the caller's array or another's: it shares.
              this.FlowArray(this.ResultPlace(function.Name), value, IsArrayPlace(value) && (value is not IrLocalRef { Local: var local } || function.Parameters.Contains(local)));
              break;
            case IrStore store:
              this.WritesElements(store.Array);
              break;
            case IrForEachCollection { Element: { } element } loop when element.Type.IsArray:
              this._arraySeeds.Add(element);
              this.UniteArrays(element, this.ElementPlace(element.Type));
              break;
          }

          foreach (var node in IrTree.Expressions(statement).SelectMany(IrTree.Nodes)) {
            switch (node) {
              case IrCollection { Op: IrCollectionOp.ListAdd or IrCollectionOp.ListSet or IrCollectionOp.ListInsert } change when change.Arguments[^1].Type.IsArray:
                this._arraySeeds.Add(this.ElementPlace(change.Arguments[^1].Type));
                this.FlowArray(this.ElementPlace(change.Arguments[^1].Type), change.Arguments[^1], true);
                break;
              case IrCollection { Op: IrCollectionOp.ListGet } get when get.Type.IsArray:
                this._arraySeeds.Add(this.ElementPlace(get.Type));
                break;
              case IrCall call:
                Arguments(call.Function, call.Arguments, 0);
                break;
              case IrMethodCall call:
                Arguments(call.Method.Function, call.Arguments, call.Target is null ? 0 : 1);
                break;
              case IrNew created:
                Arguments(created.Constructor.Function, created.Arguments, 1);
                break;
              case IrInvoke invoke:
                foreach (var argument in invoke.Arguments.Where(argument => argument.Type.IsArray))
                  this.FlowArray(this.CrossedPlace(argument.Type), argument, true);
                break;
              case IrStep { Target: IrArrayLoad stepped }:
                this.WritesElements(stepped.Array);
                break;
              case IrRef { Place: IrArrayLoad referenced }:
                this.WritesElements(referenced.Array);
                break;
              case IrIntrinsic intrinsic when !IrPurity.IsSideEffectFreeNode(intrinsic):
                // An ArrayCopy only reads the array it copies from.
                foreach (var argument in intrinsic.Arguments.Skip(intrinsic.Op == IrIntrinsicOp.ArrayCopy ? 1 : 0).Where(argument => argument.Type.IsArray))
                  this.WritesElements(argument);
                break;
              case IrIsNull test when test.Value.Type.IsArray && this.ArrayPlaceOf(test.Value) is { } tested:
                this._arraySeeds.Add(tested);
                break;
              case IrReferenceEquals same when same.Left.Type.IsArray:
                foreach (var operand in new[] { same.Left, same.Right })
                  if (this.ArrayPlaceOf(operand) is { } compared)
                    this._arraySeeds.Add(compared);
                break;
            }
          }
        }
      }

      foreach (var seed in this._arraySeeds)
        this._pooledArrays.Add(this.FindArray(seed));
      foreach (var place in this._writtenArrays.ToList())
        this._writtenArrays.Add(this.FindArray(place));
    }

    /// <summary>Notes that the module writes elements of an array value: of the place it comes from, or of a global.</summary>
    private void WritesElements(IrExpr array) {
      if (array is IrGlobalRef { Global: var global })
        this._writtenGlobals.Add(global);
      else if (this.ArrayPlaceOf(array) is { } place)
        this._writtenArrays.Add(place);
    }

    /// <summary>
    /// Whether an array flowing into a place is a table or a global whose copy a program could tell from it: PowerBASIC
    /// keeps both as native arrays, so a handle of one is a copy, which is right only while nothing writes either.
    /// </summary>
    private bool IsCopySeen(IrExpr value, object place)
      => value is IrGlobalRef or IrConstRef && (this._writtenArrays.Contains(this.FindArray(place)) || value is IrGlobalRef { Global: var global } && this._writtenGlobals.Contains(global));

    /// <summary>Every statement of a block, those of the blocks it holds included, in order.</summary>
    private static IEnumerable<IrStmt> AllStatements(IrBlock block) {
      foreach (var statement in block.Statements) {
        yield return statement;
        foreach (var nested in statement is IrBlock inner ? [inner] : IrTree.Blocks(statement))
          foreach (var deeper in AllStatements(nested))
            yield return deeper;
      }
    }

    private bool IsPooledPlace(object place) => this._pooledArrays.Count > 0 && this._pooledArrays.Contains(this.FindArray(place));

    /// <summary>Whether a local or parameter of an array type holds a handle.</summary>
    private bool IsPooled(IrLocal local) => local.Type.IsArray && this.IsPooledPlace(local);

    /// <summary>Whether a function returns a handle of an array.</summary>
    private bool ReturnsPooled(string function) => this._resultPlaces.TryGetValue(function, out var place) && this.IsPooledPlace(place);

    /// <summary>Whether an array value is a handle: read from a pooled place, or <c>null</c>.</summary>
    private bool IsPooledValue(IrExpr value) => value.Type.IsArray && value switch {
      IrNull => true,
      IrFieldLoad => true,
      IrCollection { Op: IrCollectionOp.ListGet } => true,
      IrConditional choice => this.IsPooledValue(choice.WhenTrue) || this.IsPooledValue(choice.WhenFalse),
      _ => this.ArrayPlaceOf(value) is { } place && this.IsPooledPlace(place)
    };

    /// <summary>The store of the elements of an array type, which its handles share with the lists of that type.</summary>
    private ListStore ArrayStoreOf(IrType array) {
      if (this.ElementStorage(array.Element!) is null) {
        this.Refuse(TypeUnsupportedDescriptor, $"type '{array}' has no PowerBASIC representation in profile '{profile.Name}'");
        return this.StoreOf(IrType.List(IrType.I32));
      }

      return this.StoreOf(IrType.List(array.Element!));
    }

    /// <summary>
    /// An array value as a handle: one read from a pooled place as it is; a new array, an array of
    /// values or a list copied made in a new sequence; a table or a native variable copied into one.
    /// </summary>
    private PbExpression Handle(IrExpr value) {
      if (this.IsPooledValue(value))
        return value is IrNull ? new PbInteger(0) : this.Expression(value);

      var store = this.ArrayStoreOf(value.Type);
      switch (value) {
        case IrNewArray created:
          var length = this.Expression(created.Length);
          if (length is not PbInteger { Value: >= 0 }) {
            if (length is not PbName)
              length = this.Kept(IrType.I32, length);
            this._out.Add(new PbIf([new(new PbBinary(length, "<", new PbInteger(0)), [new PbError(new PbInteger(ErrorNumbers[IrTrap.IntegerOverflow]))])], null));
          }

          store.Blank = true;
          return new PbCall(new PbName(this.StoreProcedure(store, "{New}")), [length]);
        case IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } made:
          var elements = this.Sequence(made.Arguments);
          var handle = this.Kept(IrType.I32, new PbCall(new PbName(this.StoreProcedure(store, "{New}")), [new PbInteger(elements.Count)]));
          for (var index = 0; index < elements.Count; ++index)
            this._out.Add(new PbAssign(this.PooledElement(store, handle, new PbInteger(index)), elements[index]));
          return handle;
        case IrGlobalRef:
          return this.Inexpressible("a global array the IR shares");
        default:
          return this.Pooled(value, this.Expression(value));
      }
    }

    /// <summary>An array passed to a place that holds a handle: refused for a global whose copy the program could tell from it.</summary>
    private PbExpression Shared(IrExpr value, PbExpression written, object place) => this.IsCopySeen(value, place) ? this.Inexpressible("a global array the IR shares") : this.Pooled(value, written);

    /// <summary>An array value written as PowerBASIC as a handle: a handle as it is; a native array - a table, a temporary - its elements copied into a new sequence.</summary>
    private PbExpression Pooled(IrExpr value, PbExpression written) {
      // A native array is a variable of the procedure; anything else stands in for one the backend refused.
      if (this.IsPooledValue(value) || written is not PbName native)
        return written;

      return new PbCall(new PbName(this.StoreProcedure(this.ArrayStoreOf(value.Type), "{Of}")), [new PbArrayArgument(native.Name)]);
    }

    /// <summary>The arguments of a call written, each array a pooled parameter takes as a handle and every other array as the variable that holds it.</summary>
    private List<PbExpression> Passing(string function, IReadOnlyList<IrExpr> source, List<PbExpression> written, int skip) {
      var called = this._functionsByName[function];
      for (var index = 0; index < written.Count; ++index) {
        if (!source[index].Type.IsArray)
          continue;
        if (this.IsPooled(called.Parameters[index + skip]))
          written[index] = this.Shared(source[index], written[index], called.Parameters[index + skip]);
        else if (written[index] is PbName name)
          written[index] = new PbArrayArgument(name.Name);
      }

      return written;
    }

    /// <summary>The suffix of the name of a function: a handle's for one that returns a pooled array.</summary>
    private string ResultSuffix(IrFunction function) => this.ReturnsPooled(function.Name) ? "&" : this.Suffix(function.ReturnType);

    /// <summary>The variable of a local: a <c>LONG</c> for one that holds a handle of an array.</summary>
    private PbVariable LocalOf(IrLocal local) => this.IsPooled(local) ? new(this._locals[local], new("LONG")) : this.LocalVariable(this._locals[local], local.Type);

    /// <summary>The expressions of arrays the IR shares; <see langword="null"/> for any other.</summary>
    private PbExpression? ArrayExpression(IrExpr expression) {
      switch (expression) {
        case IrNull { Type.IsArray: true }:
          return new PbInteger(0);
        case IrIsNull test when test.Value.Type.IsArray && this.IsPooledValue(test.Value):
          return new PbBinary(this.Expression(test.Value), "=", new PbInteger(0));
        case IrReferenceEquals same when same.Left.Type.IsArray && (this.IsPooledValue(same.Left) || this.IsPooledValue(same.Right)):
          var operands = this.Sequence([same.Left, same.Right]);
          return new PbBinary(this.Pooled(same.Left, operands[0]), "=", this.Pooled(same.Right, operands[1]));
        case IrArrayLoad load when this.IsPooledValue(load.Array):
          return this.PooledLoad(load);
        case IrArrayLength length when this.IsPooledValue(length.Array):
          return new PbCall(new PbName(this.SequenceProcedure("{Len}")), [this.Expression(length.Array)]);
        case IrCollection { Op: IrCollectionOp.ListFromArray, Arguments: [var source] } made when this.IsListType(made.Type) && this.IsPooledValue(source):
          return this.ListOfHandle(made, this.Expression(source));
        case IrConditional choice when this.IsPooledValue(choice):
          var condition = this.Expression(choice.Condition);
          var held = this.Temporary(IrType.I32, "choice");
          var whenTrue = new List<PbStatement>();
          this.Into(whenTrue, () => this._out.Add(new PbAssign(new PbName(held), this.Handle(choice.WhenTrue))));
          var whenFalse = new List<PbStatement>();
          this.Into(whenFalse, () => this._out.Add(new PbAssign(new PbName(held), this.Handle(choice.WhenFalse))));
          this._out.Add(new PbIf([new(condition, whenTrue)], whenFalse));
          return new PbName(held);
        default:
          return null;
      }
    }

    /// <summary>A new list of the elements of a pooled array, added one by one: the array's store and the list's are one.</summary>
    private PbExpression ListOfHandle(IrCollection made, PbExpression handle) {
      var store = this.StoreOf(made.Type);
      if (handle is not PbName)
        handle = this.Kept(IrType.I32, handle);
      var list = this.Kept(IrType.I32, new PbCall(new PbName(this.StoreProcedure(store, "{New}")), [new PbInteger(0)]));
      var index = new PbName(this.Temporary(IrType.I32, "i"));
      this._out.Add(new PbAssign(index, new PbInteger(0)));
      this._out.Add(new PbDoLoop(new(false, new PbBinary(index, "<", new PbCall(new PbName(this.SequenceProcedure("{Len}")), [handle]))), null, [
        new PbCallStatement(this.StoreProcedure(store, "{Add}"), [list, this.PooledElement(store, handle, index)]),
        new PbAssign(index, new PbBinary(index, "+", new PbInteger(1)))
      ]));
      return list;
    }

    /// <summary>The statements of arrays the IR shares; <see langword="false"/> for any other.</summary>
    private bool ArrayStatement(IrStmt statement) {
      switch (statement) {
        case IrDeclare { Initializer: { } value } declare when this.IsPooled(declare.Local):
          this._out.Add(new PbAssign(new PbName(this.LocalName(declare.Local)), this.Handle(value)));
          return true;
        case IrAssign assign when this.IsPooled(assign.Local):
          this._out.Add(new PbAssign(new PbName(this.LocalName(assign.Local)), this.Handle(assign.Value)));
          return true;
        case IrStore store when this.IsPooledValue(store.Array):
          this.PooledStore(store);
          return true;
        case IrExprStmt { Expression: IrCall or IrMethodCall or IrInvoke } call when call.Expression.Type.IsArray && this.IsPooledValue(call.Expression):
          this._out.Add(new PbAssign(new PbName(this.Temporary(IrType.I32, "discard")), this.Expression(call.Expression)));
          return true;
        default:
          return false;
      }
    }

    /// <summary>An element of a pooled array, its index checked against the length with error 9.</summary>
    private PbExpression PooledElement(ListStore store, PbExpression handle, PbExpression index)
      => new PbCall(new PbName(store.Names["{A}"]), [new PbCall(new PbName(this.SequenceProcedure("{At}")), [handle, index, new PbInteger(ErrorNumbers[IrTrap.IndexOutOfRange])])]);

    /// <summary>
    /// The operands of an element of a store, none of which calls a function of the module any more: PowerBASIC takes
    /// the address of the store's array before it evaluates a subscript or the value stored, and a call may make an
    /// array, which grows the store with <c>REDIM PRESERVE</c> and moves it (#3781).
    /// </summary>
    private List<PbExpression> Settled(IReadOnlyList<IrExpr> source) {
      var operands = this.Sequence(source);
      for (var index = 0; index < operands.Count; ++index)
        if (operands[index] is not (PbName or PbInteger) && IrTree.Nodes(source[index]).Any(node => node is IrCall or IrMethodCall or IrInvoke or IrNew))
          operands[index] = this.Kept(source[index].Type.IsArray ? IrType.I32 : source[index].Type, operands[index]);
      return operands;
    }

    /// <summary>The handle of a pooled array and an index, in the order the IR evaluates them.</summary>
    private PbExpression PooledLoad(IrArrayLoad load) {
      var operands = this.Settled([load.Array, load.Index]);
      return this.PooledElement(this.ArrayStoreOf(load.Array.Type), operands[0], operands[1]);
    }

    /// <summary>The write of an element of a pooled array: the handle, the index, then the value.</summary>
    private void PooledStore(IrStore store) {
      var operands = this.Settled([store.Array, store.Index, store.Value]);
      this._out.Add(new PbAssign(this.PooledElement(this.ArrayStoreOf(store.Array.Type), operands[0], operands[1]), operands[2]));
    }

    /// <summary>
    /// The public procedure of a function whose arrays are handles inside: native arrays in and out, so
    /// that its callers pass PowerBASIC arrays. Each array parameter is copied into a sequence first and
    /// back after the call; an array result is copied into the caller's.
    /// </summary>
    private PbProcedure Boundary(IrFunction function, PbProcedure inner) {
      var names = new HashSet<string>(inner.Parameters.Select(parameter => parameter.Name), System.StringComparer.OrdinalIgnoreCase);
      string Free(string stem) {
        var name = PowerBasicNaming.Free(stem, candidate => names.Contains(candidate) || this._moduleNames.Contains(candidate));
        names.Add(name);
        return name;
      }

      var parameters = new List<PbParameter>();
      var locals = new List<PbVariable>();
      var before = new List<PbStatement>();
      var after = new List<PbStatement>();
      var arguments = new List<PbExpression>();
      for (var index = 0; index < function.Parameters.Count; ++index) {
        var parameter = function.Parameters[index];
        var name = inner.Parameters[index].Name;
        if (!this.IsPooled(parameter)) {
          parameters.Add(inner.Parameters[index]);
          arguments.Add(inner.Parameters[index].IsArray ? new PbArrayArgument(name) : new PbName(name));
          continue;
        }

        var store = this.ArrayStoreOf(parameter.Type);
        var handle = Free("plyH");
        parameters.Add(new(false, name, this.TypeName(parameter.Type)) { IsArray = true });
        locals.Add(new(handle, new("LONG")));
        before.Add(new PbAssign(new PbName(handle), new PbCall(new PbName(this.StoreProcedure(store, "{Of}")), [new PbArrayArgument(name)])));
        after.Add(new PbCallStatement(this.StoreProcedure(store, "{To}"), [new PbName(handle), new PbArrayArgument(name)]));
        arguments.Add(new PbName(handle));
      }

      foreach (var extra in inner.Parameters.Skip(function.Parameters.Count)) {
        parameters.Add(extra);
        arguments.Add(new PbArrayArgument(extra.Name));
      }

      var call = arguments.Count == 0 ? (PbExpression)new PbName(inner.Name) : new PbCall(new PbName(inner.Name), arguments);
      var public_ = this._boundaries[function.Name];
      var body = new List<PbStatement>();
      PbTypeName? returns = null;
      if (this.ReturnsPooled(function.Name)) {
        var result = Free("result");
        var held = Free("plyR");
        var store = this.ArrayStoreOf(function.ReturnType);
        parameters.Add(new(false, result, this.TypeName(function.ReturnType)) { IsArray = true });
        locals.Add(new(held, new("LONG")));
        body.AddRange([.. before, new PbAssign(new PbName(held), call), .. after,
          new PbReDim(new PbName(result), new(new PbInteger(0), new PbBinary(new PbCall(new PbName(this.SequenceProcedure("{Len}")), [new PbName(held)]), "-", new PbInteger(1)))),
          new PbCallStatement(this.StoreProcedure(store, "{To}"), [new PbName(held), new PbArrayArgument(result)])]);
      } else if (inner.Returns is { } type) {
        returns = type;
        body.AddRange([.. before, new PbAssign(new PbName(public_), call), .. after]);
      } else {
        body.AddRange([.. before, new PbCallStatement(inner.Name, arguments), .. after]);
      }

      // A boundary has a handle at least: of a parameter or of the result.
      return new PbProcedure(public_, parameters, returns, [new PbLocal(locals), .. body]);
    }
  }
}
