using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.Backends.Rust.Emit;
using Polypiler.Core.Backends.Rust.Naming;
using Polypiler.Core.Backends.Rust.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  /// <summary>The code for two views of one array passed where one of them is written, which safe Rust cannot borrow twice.</summary>
  public const string MayAlias = "PLY1566";

  /// <summary>The registered diagnostic of <see cref="MayAlias"/>.</summary>
  [Diagnostic]
  public static readonly DiagnosticDescriptor MayAliasDescriptor = new(MayAlias, DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct, "{0}", "rust.backend.aliasing");

  private sealed partial class Writer {

    /// <summary>What every function of the module does with arrays.</summary>
    private IReadOnlyDictionary<string, FunctionArrays> _arrays = new Dictionary<string, FunctionArrays>();

    /// <summary>The facts of the function being written.</summary>
    private FunctionArrays _arrayFacts = new();

    /// <summary>The parameters of the function being written that are arrays, with their positions.</summary>
    private Dictionary<IrLocal, int> _arrayParameters = [];

    /// <summary>Whether the array a function returns is borrowed exclusively.</summary>
    private static bool ResultIsMutable(IrFunction function, FunctionArrays facts)
      => facts.Result == ArrayHolder.Borrowed && facts.ResultParameters.All(facts.MutableParameters.Contains);

    /// <summary>The Rust type of the elements of an array type; refused for any but a scalar.</summary>
    private string ElementType(IrType array) => this._stringNulls.ElementsMayBeNull(array) ? NullableString : array.Element is { } element && (TypeName(element) is not null || element.IsStruct && !IsBuffer(element) || element.IsEnum || element.IsString || element.IsFunction || element.IsBigInt || element.IsVariant) ? this.Type(element) : ((RsPath)this.Refuse($"an array of {array.Element}")).Name;

    /// <summary>
    /// The lifetime the result of a function borrows with, where Rust cannot elide it - more than one parameter
    /// is a reference, an array, a borrowed string or an object behind <c>&amp;</c>: <c>'a</c>, or empty.
    /// </summary>
    private string Lifetime(IrFunction function, FunctionArrays facts)
      => facts.Result == ArrayHolder.Borrowed && function.Parameters.Select((parameter, index) => (parameter, index))
        .Count(pair => pair.parameter.Type.IsArray || !pair.parameter.Type.IsPointer && this.ParameterType(function, pair.index).Contains('&', StringComparison.Ordinal)) > 1 ? "'a " : "";

    /// <summary>The type of a parameter: an array borrowed shared or exclusive, with the result's lifetime where it borrows from it.</summary>
    private string ParameterType(IrFunction function, int index) {
      var parameter = function.Parameters[index];
      if (parameter.Type.IsLazySequence)
        return this.SequenceParameterType(parameter.Type);
      if (parameter.Type.IsString)
        return this._stringNulls.MayBeNull(function.Name, parameter) ? NullableString : BorrowedString;
      if (IsError(parameter.Type))
        return ((RsPath)this.Refuse("an exception passed as a value")).Name;
      if (this.IsPlain(parameter.Type))
        return this.PlainParameterType(function, index);
      if (parameter.Type.IsObject)
        return this.ObjectParameterType(parameter);
      if (parameter.Type.IsView)
        return this.ViewType(parameter.Type, this.WritesView(parameter));
      if (parameter.Type.IsCollection)
        return this.CollectionParameterType(function, index);
      if (parameter.Type.IsVariant)
        return this.VariantParameterType(function, index);
      if (!parameter.Type.IsArray)
        return this.Type(parameter.Type);
      // A parameter moved in and given back (#3165): the vector itself.
      if (this._arrayFacts.MovedParameters.Contains(index))
        return this.IsNullableArray(parameter) ? this.NullableArrayType(parameter.Type, false) : $"Vec<{this.ElementType(parameter.Type)}>";
      if (this.IsNullableArray(parameter))
        return this._arrayFacts.MutableParameters.Contains(index) ? $"Option<&mut [{this.ElementType(parameter.Type)}]>"
          : $"Option<&{(this._arrayFacts.ResultParameters.Contains(index) ? this.Lifetime(function, this._arrayFacts) : "")}[{this.ElementType(parameter.Type)}]>";

      var lifetime = this._arrayFacts.ResultParameters.Contains(index) ? this.Lifetime(function, this._arrayFacts) : "";
      return $"&{lifetime}{(this._arrayFacts.MutableParameters.Contains(index) ? "mut " : "")}[{this.ElementType(parameter.Type)}]";
    }

    /// <summary>The result type of a function, <see langword="null"/> for none.</summary>
    private string? ResultType(IrFunction function) {
      var returnType = function.ReturnType.IsAsync ? function.ReturnType.Element! : function.ReturnType;
      if (returnType == IrType.Void)
        return null;
      if (IsError(returnType))
        return ((RsPath)this.Refuse("an exception returned as a value")).Name;
      if (returnType.IsObject)
        return this.ObjectType(returnType, this._nullness.ReturnsNull(function.Name));
      if (returnType.IsString && this._stringNulls.ReturnsNull(function.Name))
        return NullableString;
      if (returnType.IsCollection)
        return this.CollectionType(returnType);
      if (!returnType.IsArray)
        return this.Type(returnType);
      if (this._arrayNulls.ReturnsNull(function.Name))
        // A parameter that may be null handed back is the Option of its borrow (#2551).
        return this._arrayFacts.Result == ArrayHolder.Owned ? this.NullableArrayType(returnType, false)
          : !ResultIsMutable(function, this._arrayFacts) ? $"Option<&{this.Lifetime(function, this._arrayFacts)}[{this.ElementType(returnType)}]>"
          : ((RsPath)this.Refuse("an exclusively borrowed array result that may be null")).Name;

      var element = this.ElementType(returnType);
      return this._arrayFacts.Result == ArrayHolder.Borrowed
        ? $"&{this.Lifetime(function, this._arrayFacts)}{(ResultIsMutable(function, this._arrayFacts) ? "mut " : "")}[{element}]"
        : $"Vec<{element}>";
    }

    /// <summary>The type of a local: an array owned as a vector or borrowed.</summary>
    private string? LocalType(IrLocal local) {
      if (local.Type.IsArray && this.IsFieldAlias(local))
        return null;

      if (IsError(local.Type))
        return ErrorType;
      if (local.Type.IsObject)
        return this.ObjectType(local.Type, this.MayBeNull(local));
      if (local.Type.IsString && this.IsNullableString(local))
        return NullableString;
      if (local.Type.IsView)
        return this.ViewType(local.Type, this.WritesView(local));
      if (local.Type.IsCollection)
        return this.IsBorrowedCollection(local) ? this.BorrowedCollectionType(local) : this.CollectionType(local.Type);
      if (!local.Type.IsArray)
        return this.Type(local.Type);
      if (this.IsNullableArray(local))
        return this.NullableArrayType(local.Type, this.IsReference(local));

      var element = this.ElementType(local.Type);
      return this._arrayFacts.Locals.GetValueOrDefault(local) == ArrayHolder.Borrowed
        ? $"&{(this._arrayFacts.MutableLocals.Contains(local) ? "mut " : "")}[{element}]"
        : $"Vec<{element}>";
    }

    /// <summary>Whether a local is an owned array that is written, which needs <c>let mut</c>.</summary>
    private bool IsWrittenVector(IrLocal local)
      => local.Type.IsArray && (this._arrayFacts.Locals.GetValueOrDefault(local) == ArrayHolder.Owned && this._arrayFacts.MutableLocals.Contains(local) || this.IsWrittenArrayOfAClosure(local));

    /// <summary>
    /// Whether a variable a closure declares with a new array writes it: the analysis of the function's arrays sees the
    /// function's own statements, not those of the closures it makes (a copy taken where a call hands an array on, #2519).
    /// </summary>
    private bool IsWrittenArrayOfAClosure(IrLocal local) {
      bool Names(IrExpr array) => array is IrLocalRef reference && reference.Local == local;
      var body = this._function.Body;
      return IrClosures.Within(body).Any(statement => statement is IrDeclare { Initializer: IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } } declare && declare.Local == local)
        && !ArrayOwnership.Statements(body).Any(statement => statement is IrDeclare declare && declare.Local == local)
        && (IrClosures.Within(body).Any(statement => statement is IrStore store && Names(store.Array))
          || IrTree.Nodes(body).Any(node => node is IrStep { Target: IrArrayLoad stepped } && Names(stepped.Array)
            || node is IrIntrinsic { Op: IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig } fill && Names(fill.Arguments[0])));
    }

    /// <summary>Whether an array variable is a reference already: a parameter, or a local that borrows.</summary>
    private bool IsReference(IrLocal local)
      => !this._owned.Contains(local) && this._arrayParameters.TryGetValue(local, out var position) ? !(this._reassigned.Contains(local) && this._arrayFacts.CopiedParameters.Contains(position)) && !this._arrayFacts.MovedParameters.Contains(position)
        : this._arrayFacts.Locals.GetValueOrDefault(local) == ArrayHolder.Borrowed;

    /// <summary>The value a local of an array type is given: the vector itself, or a borrow.</summary>
    private RsExpression ArrayInitial(IrLocal local, IrExpr value)
      => this.IsFieldAlias(local) ? this.FieldAlias(local)
        : this.IsNullableArray(local) ? this.NullableArray(value, this.IsReference(local))
        : !this.IsReference(local) ? this.Vector(value, this.IsMove(local, value)) : this.Borrow(value, this._arrayFacts.MutableLocals.Contains(local));

    /// <summary>Whether a variable takes the vector of another that never names it again: a move, not a clone.</summary>
    private bool IsMove(IrLocal local, IrExpr value)
      => value is IrLocalRef { Local: var source } && this._arrayFacts.Moves.Any(statement => ArrayOwnership.MoveOf(statement) == (local, source));

    /// <summary>The array a function returns: a vector it owns, or the borrow of a parameter.</summary>
    private RsExpression ArrayResult(IrFunction function, IrExpr value)
      => ReturnsField(value) && this.ResultWritten(function.Name, new HashSet<string>(StringComparer.Ordinal)) ? this.Refuse("a field's array returned to a caller that writes it")
        : this._arrayNulls.ReturnsNull(function.Name) ? this.NullableArray(value, this._arrayFacts.Result == ArrayHolder.Borrowed)
        : this._arrayFacts.Result == ArrayHolder.Owned ? this.Vector(value, true) : this.Borrow(value, ResultIsMutable(function, this._arrayFacts));

    /// <summary>
    /// An array as a vector the receiving place owns: a new one, the result of a call that makes one,
    /// an owned local - moved where it is returned, cloned where it changes hands - or a borrowed one
    /// copied, which the ownership analysis allows only for an array nothing writes.
    /// </summary>
    private RsExpression Vector(IrExpr array, bool move = true) {
      switch (array) {
        case IrThrowExpression thrown:
          return this.Throw(thrown.Exception);
        case IrGlobalRef { Global: var global } when this.IsUnwrittenTable(global):
          return this.LockedCopy(global);
        case IrGlobalRef:
          return this.Refuse("a global array used as a whole");
        case IrCollection { Op: IrCollectionOp.ListGet } element when this.IsNullableArray(array):
          return new RsMethodCall(this.ListElement(element, false), "clone", []) { Type = array.Type };
        case IrCollection { Op: IrCollectionOp.ListCopyToArray or IrCollectionOp.ListGet }:
          return this.Expression(array);
        case IrLocalRef { Local: var alias } when this._takenAliases.Contains(alias):
          // An array taken out of its field is the variable's own (#2549).
          RsExpression taken = new RsPath(this._locals[alias]) { Type = array.Type };
          if (!move || !this.IsLastUse((IrLocalRef)array))
            taken = new RsMethodCall(taken, "clone", []) { Type = array.Type };
          // The Option of a field that may be null, the null trapping.
          return this.IsOptionGuard(alias) ? this.NullReference(taken) : taken;
        case IrLocalRef { Local: var alias } when this.IsFieldAlias(alias):
          // A copy would part the variable from the field, which .NET shares with whoever takes it.
          return this.Refuse("a variable that names a field's array given away as a whole");
        case IrLocalRef or IrBind or IrCall when this.IsNullableArray(array):
          return new RsMethodCall(this.Receiver(this.NonNullArray(array, false)), "to_vec", []) { Type = array.Type };
        case IrNewArray creation:
          return new RsMacro("vec", [new RsArray([this.Zero(creation.Type.Element!)]) { Count = this.Length(creation.Length) }]) { Bracketed = true, Type = array.Type };
        case IrHost { Op: IrHostOp.SecureRandomBytes }:
          return this.Expression(array);
        case IrIntrinsic { Op: IrIntrinsicOp.ArrayOf, Arguments.Count: 0 }:
          return new RsCall(new RsPath("Vec::new"), []) { Type = array.Type };
        case IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } literal:
          return new RsMacro("vec", [new RsArray([.. literal.Arguments.Select(argument => this.ElementValue(argument, array.Type))])]) { Bracketed = true, Type = array.Type };
        case IrLocalRef { Local: var local } when !this.IsReference(local):
          var vector = new RsPath(this._locals[local]) { Type = array.Type };
          return move ? vector : new RsMethodCall(vector, "clone", []) { Type = array.Type };
        case IrLocalRef { Local: var local }:
          return new RsMethodCall(new RsPath(this._locals[local]), "to_vec", []) { Type = array.Type };
        case IrCall call when this._arrays.TryGetValue(call.Function, out var callee) && callee.Result == ArrayHolder.Owned:
          return this.Expression(call);
        case IrMethodCall when this.IsNullableArray(array):
          return new RsMethodCall(this.Receiver(this.NonNullArray(array, false)), "to_vec", []) { Type = array.Type };
        case IrMethodCall:
          return this.Expression(array);
        case IrFieldLoad { Target.Type.IsObject: true } load:
          return new RsMethodCall(this.FieldArray(load, false), "clone", []) { Type = array.Type };
        case IrFieldLoad { Target.Type.IsStruct: true }:
          return this.Refuse("the array of a struct field held by a second owner");
        case IrIntrinsic { Op: IrIntrinsicOp.StrSplit or IrIntrinsicOp.StrToCodeUnits or IrIntrinsicOp.EnumNames or IrIntrinsicOp.EnumValues or IrIntrinsicOp.ViewToArray }:
          return this.Expression(array);
        case IrAwait { Operand: IrAsync { Op: IrAsyncOp.WhenAll } }:
          return this.Expression(array);
        case IrAwait { Operand: IrAsync { Op: IrAsyncOp.FromResult } result }:
          return this.Vector(result.Arguments[0], move);
        case IrAwait { Operand: IrCall }:
          return this.Expression(array);
        case IrCall call:
          return new RsMethodCall(this.Expression(call), "to_vec", []) { Type = array.Type };
        case IrInvoke:
          // A function value gives a vector of its own.
          return this.Expression(array);
        case IrConditional choice:
          return this.Choice(choice, branch => this.Vector(branch, move));
        default:
          return this.Refuse("an array that is both owned and borrowed");
      }
    }

    /// <summary>
    /// An array as a borrow, <c>&amp;[T]</c> or <c>&amp;mut [T]</c>: a reference as it is, a vector
    /// or a table borrowed (a table only where it is read: the source of a copy, an element loop), a
    /// temporary array borrowed for the statement.
    /// </summary>
    private RsExpression Borrow(IrExpr array, bool mutable) {
      switch (array) {
        case IrThrowExpression thrown:
          return this.Throw(thrown.Exception);
        case IrGlobalRef { Global: var global } when !mutable && this.IsUnwrittenTable(global):
          // A table nothing writes, lent to a function that only reads it: a copy no one can tell from it.
          return new RsReference(false, this.LockedCopy(global)) { Type = array.Type };
        case IrGlobalRef:
          return this.Refuse("a global array used as a whole");
        case IrCollection { Op: IrCollectionOp.ListGet, Arguments: [IrLocalRef { Local: var list }, var index] } element when mutable && !this.IsSharedCollection(list.Type): {
          // The list is borrowed for the row before the position is evaluated: the position, which reads its length, is bound first (#2520).
          var at = this.Temporary("at");
          var bound = new RsLet(at, false, null, this.Helper("ply_list_index", IrType.U64, this.Expression(index), new RsMethodCall(this.CollectionPlace(element.Arguments[0]), "len", [])));
          var row = this.ElementArray(list.Type, new RsIndex(this.CollectionPlace(element.Arguments[0], true), new RsPath(at) { Type = IrType.U64 }) { Type = element.Type }, true);
          return new RsBlockExpression(new RsBlock([bound], this.IsNullableArray(array) ? row : new RsReference(true, row) { Type = array.Type })) { Type = array.Type };
        }
        case IrCollection { Op: IrCollectionOp.ListGet } element when this.IsNullableArray(array):
          return this.ListElement(element, mutable);
        case IrCollection { Op: IrCollectionOp.ListGet } element:
          return new RsReference(mutable, this.ListElement(element, mutable)) { Type = array.Type };
        case IrLocalRef { Local: var alias } when this.IsFieldAlias(alias) && !this.IsOptionGuard(alias):
          return this.FieldAliasSlice(alias, mutable);
        // The guard of a field's Option, like any variable that may be null, is checked where it is lent.
        case IrLocalRef or IrBind or IrCall when this.IsNullableArray(array):
          return mutable ? this.WrittenNullableArray(array) : this.NonNullArray(array, true);
        case IrFieldLoad { Target.Type.IsObject: true } load when !mutable && this._arrayNulls.MayBeNull(load.Field):
          return this.FieldArray(load, false);
        case IrFieldLoad { Target.Type.IsObject: true } load:
          return new RsReference(mutable, this.FieldArray(load, mutable)) { Type = array.Type };
        case IrFieldLoad { Target.Type.IsStruct: true } load:
          return new RsReference(mutable, this.Place(load, mutable)) { Type = array.Type };
        case IrLocalRef { Local: var local } when this.IsReference(local):
          return new RsPath(this._locals[local]) { Type = array.Type };
        case IrLocalRef reference:
          return new RsReference(mutable, new RsPath(this._locals[reference.Local]) { Type = array.Type }) { Type = array.Type };
        case IrConstRef table when this._constants.TryGetValue(table.Constant.Name, out var name):
          return new RsReference(false, new RsPath(name) { Type = array.Type }) { Type = array.Type };
        case IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } literal:
          return new RsReference(mutable, new RsArray([.. literal.Arguments.Select(argument => this.LiteralElement(argument, literal.Type))]) { Type = array.Type }) { Type = array.Type };
        case IrNewArray { Length: IrConst } creation when creation.Type.Element!.IsNumeric || creation.Type.Element == IrType.Bool:
          // A new array of a constant length of values lent for the statement is an array of Rust, no vector (clippy's useless_vec,
          // #2549); one of elements that are not Copy, a BigInt's, is a vector, as [x; n] needs Copy.
          return new RsReference(mutable, new RsArray([this.Zero(creation.Type.Element!)]) { Count = this.Length(creation.Length), Type = array.Type }) { Type = array.Type };
        case IrCall call when this._arrays.TryGetValue(call.Function, out var callee) && callee.Result != ArrayHolder.Owned:
          return this.Expression(call);
        case IrConditional choice when !mutable && ThrownChoices.GuardsNull(choice):
          // The one branch that gives a value lends the slice the Option holds, which Rust dereferences by itself (clippy's explicit_auto_deref).
          return this.Choice(choice, branch => this.Borrow(branch, false) switch {
            RsUnary { Operator: "*", Operand: var held } => held,
            var lent => lent
          });
        case IrConditional choice when this.HoldsNew(choice) && mutable:
          return this.Refuse("an exclusive borrow of a choice between a new array and another one");
        case IrConditional choice when this.HoldsNew(choice):
          // A temporary borrowed in a branch would not outlive the branch: the choice owns the vector, the borrow takes it all.
          return new RsReference(false, new RsParenthesized(this.Choice(choice, branch => this.Vector(branch, false)))) { Type = array.Type };
        case IrConditional choice when this.HoldsCell(choice) && mutable:
          return this.Refuse("an exclusive borrow of a choice between the arrays of two objects");
        case IrConditional choice when this.HoldsCell(choice):
          // So would the guard of a field's cell (E0716): the choice owns a copy, which nothing writes through a shared borrow (#3556).
          return new RsReference(false, new RsParenthesized(this.Choice(choice, branch => this.Vector(branch, false)))) { Type = array.Type };
        case IrConditional choice:
          return this.Choice(choice, branch => this.Borrow(branch, mutable));
        case IrBind bind when !mutable:
          // A bind left inside its expression, the second row of two read in one (#3159): the assignment, then its variable lent.
          return new RsBlockExpression(new RsBlock([new RsExpressionStatement(this.Assignment(bind.Local, bind.Value))], this.Borrow(new IrLocalRef(bind.Local), false))) { Type = array.Type };
        default:
          return new RsReference(mutable, this.Vector(array)) { Type = array.Type };
      }
    }

    /// <summary>An array as the target of an index or a method: a variable or a table as it is, a literal as an array, anything else borrowed.</summary>
    private RsExpression ArrayTarget(IrExpr array, bool mutable = false) => array switch {
      IrCollection { Op: IrCollectionOp.ListGet } element => this.ListElement(element, mutable),
      IrLocalRef or IrBind or IrCall when this.IsNullableArray(array) => mutable ? this.WrittenNullableArray(array) : this.NonNullArray(array, false),
      IrLocalRef reference => new RsPath(this._locals[reference.Local]) { Type = array.Type },
      IrFieldLoad { Target.Type.IsObject: true } load => this.FieldArray(load, mutable),
      IrFieldLoad { Target.Type.IsStruct: true } load => this.Place(load, mutable),
      IrConstRef table when this._constants.TryGetValue(table.Constant.Name, out var name) => new RsPath(name) { Type = array.Type },
      IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } literal when !mutable => new RsArray([.. literal.Arguments.Select(argument => this.LiteralElement(argument, literal.Type))]) { Type = array.Type },
      IrCall => this.Expression(array),
      IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ViewToArray } => this.Vector(array),
      // A listing of an enum only read is an array, not a vector (clippy's useless_vec).
      IrIntrinsic { Op: IrIntrinsicOp.EnumNames or IrIntrinsicOp.EnumValues } listing when this.Expression(listing) is RsMacro { Bracketed: true } vector => vector.Arguments[0],
      IrConditional choice when this.HoldsNew(choice) && !mutable => new RsParenthesized(this.Choice(choice, branch => this.Vector(branch, false))) { Type = array.Type },
      _ => new RsParenthesized(this.Borrow(array, mutable)) { Type = array.Type }
    };

    /// <summary>
    /// An array an element loop runs over: a shared borrow as it is, an exclusive one through
    /// <c>iter()</c>, which leaves the borrow usable after the loop, a vector or a table borrowed.
    /// </summary>
    private RsExpression Iterated(IrExpr array) => array switch {
      IrLocalRef { Local: var local } when this._arrayParameters.TryGetValue(local, out var position) && this._arrayFacts.MutableParameters.Contains(position)
        || this._arrayFacts.Locals.GetValueOrDefault(local) == ArrayHolder.Borrowed && this._arrayFacts.MutableLocals.Contains(local)
        => new RsMethodCall(new RsPath(this._locals[local]), "iter", []),
      _ => this.Borrow(array, false)
    };

    /// <summary>Whether an array expression may give a new array: a new one, a literal, a call that makes one, a choice of such.</summary>
    private bool HoldsNew(IrExpr array) => array switch {
      IrNewArray or IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } => true,
      IrCall call => this._arrays.TryGetValue(call.Function, out var callee) && callee.Result == ArrayHolder.Owned,
      IrConditional choice => this.HoldsNew(choice.WhenTrue) || this.HoldsNew(choice.WhenFalse),
      _ => false
    };

    /// <summary>Whether an array expression may borrow the cell of an object's field, whose guard ends with the branch it is made in.</summary>
    private bool HoldsCell(IrExpr array) => array switch {
      IrFieldLoad { Target.Type.IsObject: true } load => !this.IsPlain(load.Target.Type),
      IrConditional choice => this.HoldsCell(choice.WhenTrue) || this.HoldsCell(choice.WhenFalse),
      _ => false
    };

    /// <summary><c>if c { a } else { b }</c> of two arrays written the same way.</summary>
    private RsIf Choice(IrConditional choice, Func<IrExpr, RsExpression> branch) {
      var otherwise = branch(choice.WhenFalse);
      return new RsIf(this.Expression(choice.Condition), Branch(branch(choice.WhenTrue)),
        otherwise is RsIf nested ? nested : new RsBlockExpression(Branch(otherwise))) { Type = choice.Type };
    }

    /// <summary>A branch of a choice as a block: one that leaves - a throw the function hands on, one nothing catches - is a statement, as it gives no value.</summary>
    private static RsBlock Branch(RsExpression value) => value switch {
      RsBlockExpression { Block: var block } => block,
      RsReturn or RsBreak or RsContinue or RsCall { Callee: RsPath { Name: "ply_unhandled" or "ply_uncaught" or "ply_thrown" } } => new RsBlock([new RsExpressionStatement(value)], null),
      _ => new RsBlock([], value)
    };

    /// <summary>The zero of an element type: <c>0</c>, <c>0.0</c>, <c>false</c>, <c>ply_big(0)</c>.</summary>
    private RsExpression Zero(IrType element) => this._standIns.TryGetValue(element, out var parameter) ? new RsCall(new RsPath(parameter + "::default"), []) { Type = element }
      : element.IsFunction ? new RsPath("None")
      : element.IsBigInt ? this.BigLiteral(0)
      : element.IsVariant ? new RsPath(this.Kind(IrVariantTag.Empty))
      : element.IsStruct || element.IsEnum
      ? new RsCall(new RsPath(this.Type(element) + "::default"), []) { Type = element }
      : TypeName(element) is null ? this.Refuse($"an array of {element}") : Literal(new IrConst(element, 0)) with { Type = null };

    /// <summary>A length as a <c>usize</c>: a constant as it is, the length of an array as <c>len()</c>, a negative one trapping with an overflow, as a new array's does.</summary>
    /// <summary>
    /// Secure random bytes (#2687): a vector of as many zeros as the count says, which a read of the system's
    /// <c>/dev/urandom</c> fills, with no crate the module would have to depend on; a negative count traps as an array's length does.
    /// </summary>
    private RsExpression SecureBytes(IrHost secure) {
      const string bytes = "ply_secure";
      var source = new RsMethodCall(new RsCall(new RsPath("std::fs::File::open"), [new RsString("/dev/urandom")]), "expect", [new RsString("secure random source")]);
      var read = new RsMethodCall(new RsCall(new RsPath("std::io::Read::read_exact"), [new RsReference(true, source), new RsReference(true, new RsPath(bytes))]), "expect", [new RsString("secure random source")]);
      return new RsBlockExpression(new RsBlock([
        new RsLet(bytes, true, null, new RsMacro("vec", [new RsArray([new RsLiteral("0u8")]) { Count = this.Length(secure.Arguments[0]) }]) { Bracketed = true }),
        new RsExpressionStatement(read)
      ], new RsPath(bytes))) { Type = secure.Type };
    }

    private RsExpression Length(IrExpr length) {
      switch (length) {
        case IrConst { Value: >= 0 } constant:
          return new RsLiteral(constant.Value.ToString(CultureInfo.InvariantCulture));
        case IrArrayLength measured:
          return new RsMethodCall(this.ArrayTarget(measured.Array), "len", []);
      }

      var value = this.Expression(length);
      if (!length.Type.IsSigned)
        return this.Cast(value, IrType.U64) with { Target = "usize" };

      return this.Checked(new RsCall(new RsPath("usize::try_from"), [Suffixed(value)]), IrTrap.IntegerOverflow);
    }

    /// <summary>The number of elements of an array, as the IR's <c>i32</c>.</summary>
    private RsExpression ArrayLength(IrArrayLength length) => length.Array is IrIntrinsic { Op: IrIntrinsicOp.EnumNames or IrIntrinsicOp.EnumValues } listing
      ? Literal(new IrConst(IrType.I32, EnumOperations.Of(listing).Members.Count))
      : this.Cast(new RsMethodCall(this.ArrayTarget(length.Array), "len", []), length.Type);

    /// <summary>
    /// <c>a[i] = v</c>. Rust evaluates the value before the place, the IR the index first: an index
    /// that is no variable or constant, beside a value that is none either, is bound before.
    /// </summary>
    private void Store(IrStore store, List<RsStatement> into) {
      if (this.ZippedElement(store.Array, store.Index) is { } zipped) {
        into.Add(new RsExpressionStatement(new RsAssign(zipped, "=", this.ElementValue(store.Value, store.Array.Type))));
        return;
      }

      var shared = this.SharedListTarget(store.Array, into);
      var target = shared ?? this.ArrayTarget(store.Array, true);
      var bound = shared is not null || IsFieldArray(store.Array);
      RsExpression index;
      if (store.Index is IrStep { Target: IrLocalRef counter } step) {
        // a[i++] = v: the index, then the step, as statements of their own.
        var name = this.Temporary("index");
        if (step.Postfix)
          into.Add(new RsLet(name, false, null, this.Index(counter)));
        into.Add(new RsExpressionStatement(this.StepAssignment(counter, step)));
        if (!step.Postfix)
          into.Add(new RsLet(name, false, null, this.Index(counter)));
        index = new RsPath(name);
      } else if (store.Index is not (IrLocalRef or IrConst) && (store.Value is not (IrLocalRef or IrConst or IrConstRef) || HasEffect(store.Index) || bound)) {
        var name = this.Temporary("index");
        into.Add(new RsLet(name, false, null, this.Index(store.Index)));
        index = new RsPath(name);
      } else {
        index = this.Index(store.Index);
      }

      // The value of an element of a field or of a shared list first, so that it holds no borrow of either when the element is written.
      if (bound && store.Value is not (IrLocalRef or IrConst or IrConstRef)) {
        var name = this.Temporary("value");
        into.Add(new RsLet(name, false, null, this.ElementValue(store.Value, store.Array.Type)));
        into.Add(new RsExpressionStatement(new RsAssign(this.Element(target, index, store.Value.Type, true), "=", new RsPath(name))));
        return;
      }

      var element = this.Element(target, index, store.Value.Type, true);
      if (store.Value is IrBinary { Left: IrArrayLoad self } binary && Same(self.Array, store.Array) && Same(self.Index, store.Index) && store.Index is IrLocalRef or IrConst
        && Compound(binary) is { } op) {
        into.Add(new RsExpressionStatement(new RsAssign(element, op + "=", this.Operand(this.Expression(binary.Right), 2))));
        return;
      }

      // The element as the right operand of an operator that commutes, lo[0] = tl + yl + lo[0] of asymmetric/hawk.js's two_sum: the same compound form,
      // where the other operand has no effect that could write the element.
      if (store.Value is IrBinary { Right: IrArrayLoad other } swapped && Same(other.Array, store.Array) && Same(other.Index, store.Index) && store.Index is IrLocalRef or IrConst
        && Compound(swapped) is "&" or "|" or "^" or "+" or "*" && !HasEffect(swapped.Left)) {
        into.Add(new RsExpressionStatement(new RsAssign(element, Compound(swapped) + "=", this.Operand(this.Expression(swapped.Left), 2))));
        return;
      }

      into.Add(new RsExpressionStatement(new RsAssign(element, "=", this.ElementValue(store.Value, store.Array.Type))));
    }

    /// <summary>
    /// A step of an element: the index evaluated once into a binding, the element read, stepped and
    /// written back; as an expression a block that gives the old or the new value.
    /// </summary>
    private RsExpression ElementStep(IrArrayLoad load, IrStep step, bool statement) {
      var statements = new List<RsStatement>();
      var index = this.Index(load.Index);
      if (load.Index is not (IrLocalRef or IrConst)) {
        var name = this.Temporary("index");
        statements.Add(new RsLet(name, false, null, index));
        index = new RsPath(name);
      }

      // An element of an array a list holds: the list's slot bound first, read in a statement of its own, so that
      // no borrow of the list is held while the change holds it.
      var listed = this.SharedListTarget(load.Array, statements);
      var element = this.Element(listed ?? this.ArrayTarget(load.Array, true), index, load.Type, true);
      if (listed is not null) {
        var before = this.Temporary("old");
        statements.Add(new RsLet(before, false, null, this.Element(this.ArrayTarget(load.Array), index, load.Type, false)));
        var previous = new RsPath(before) { Type = load.Type };
        statements.Add(new RsExpressionStatement(new RsAssign(element, "=", this.Stepped(previous, step))));
        return new RsBlockExpression(new RsBlock(statements, statement ? null : step.Postfix ? previous : this.Stepped(previous, step))) { Type = load.Type };
      }

      if (statement && load.Type.IsFloat) {
        statements.Add(new RsExpressionStatement(new RsAssign(element, step.Increment ? "+=" : "-=", Literal(new IrConst(load.Type, IrOperators.Bits(load.Type, 1.0))))));
        return new RsBlockExpression(new RsBlock(statements, null));
      }

      // An element of an array a shared object's cell holds is read in a statement of its own: the guard of a
      // borrow on the right of the assignment would live on while the left borrows the cell again (#3325).
      if (statement && load.Array is IrFieldLoad { Target.Type.IsObject: true } field && !this.IsPlain(field.Target.Type)) {
        var read = this.Temporary("old");
        statements.Add(new RsLet(read, false, null, this.Element(this.ArrayTarget(load.Array), index, load.Type, false)));
        statements.Add(new RsExpressionStatement(new RsAssign(element, "=", this.Stepped(new RsPath(read) { Type = load.Type }, step))));
        return new RsBlockExpression(new RsBlock(statements, null));
      }

      if (statement) {
        statements.Add(new RsExpressionStatement(new RsAssign(element, "=", this.Stepped(element, step))));
        return new RsBlockExpression(new RsBlock(statements, null));
      }

      var old = this.Temporary("old");
      statements.Add(new RsLet(old, false, null, element));
      var oldValue = new RsPath(old) { Type = load.Type };
      var stepped = this.Stepped(oldValue, step);
      statements.Add(new RsExpressionStatement(new RsAssign(element, "=", stepped)));
      return new RsBlockExpression(new RsBlock(statements, step.Postfix ? oldValue : element)) { Type = load.Type };
    }

    /// <summary>The value an element of an array is given: a string as a vector of its own.</summary>
    private RsExpression ElementValue(IrExpr value, IrType? array = null) => value.Type.IsString
      ? array is not null && this._stringNulls.ElementsMayBeNull(array) ? this.NullableStringValue(value) : this.StringValue(value)
      : this.Argument(value);

    /// <summary>An element of a literal lent for a statement: an <c>Option</c> of a string where the array holds such ones (#3317).</summary>
    private RsExpression LiteralElement(IrExpr value, IrType array) => this._stringNulls.ElementsMayBeNull(array) ? this.NullableStringValue(value) : Suffixed(this.Expression(value));

    /// <summary>Whether two expressions are the same variable, table or constant.</summary>
    private static bool Same(IrExpr first, IrExpr second) => (first, second) switch {
      (IrLocalRef a, IrLocalRef b) => a.Local == b.Local,
      (IrConstRef a, IrConstRef b) => a.Constant == b.Constant,
      (IrConst a, IrConst b) => a == b,
      _ => false
    };

    /// <summary>Whether evaluating an expression may change a variable or call a function.</summary>
    private static bool HasEffect(IrExpr expression) => IrTree.Nodes(expression).Any(node => node is IrStep or IrCall or IrMethodCall or IrInvoke or IrAwait or IrForeignCall);

    /// <summary>A name for a binding the translation adds, unused by the function.</summary>
    private string Temporary(string stem) {
      var name = stem;
      for (var suffix = 1; this._taken.Contains(name); ++suffix)
        name = stem + suffix.ToString(CultureInfo.InvariantCulture);

      this._taken.Add(name);
      return name;
    }

    /// <summary>The names the function being written has taken.</summary>
    private HashSet<string> _taken = new(StringComparer.Ordinal);

    /// <summary>
    /// <c>Array.Copy</c>: within one array the spelling function <c>ply_copy_within</c>
    /// (<c>copy_within</c>), between two <c>ply_copy</c> (<c>copy_from_slice</c>); each checks both
    /// ranges with <c>ply_range</c> before it copies anything.
    /// </summary>
    private RsExpression ArrayCopy(IrIntrinsic copy) {
      if (copy.Arguments[0].Type.Element is { IsVariant: true })
        return this.Refuse("a copy into an array of dynamic values");

      var (source, sourceIndex, target, targetIndex, count) = (copy.Arguments[0], copy.Arguments[1], copy.Arguments[2], copy.Arguments[3], copy.Arguments[4]);
      if (source is IrLocalRef { Local: var a } && target is IrLocalRef { Local: var b } && a == b || source is IrFieldLoad && IsFieldPath(source) && source.Equals(target))
        return this.Spelled(new RsCall(new RsPath(this.CopyHelper(true)), [this.Borrow(target, true), this.Expression(sourceIndex), this.Expression(targetIndex), this.Expression(count)]));

      // A copy into a global array, the slice a module's start copies into its global (#2668, block/darkcrypt-cobra128576.js):
      // the copy runs under the global's lock, the source and the positions evaluated before it, as they may take a lock themselves.
      if (target is IrGlobalRef { Global: var global } && IsLocked(global)) {
        this.CheckReplaced(global, sourceIndex, targetIndex, count);
        if (source is IrGlobalRef { Global: var same } && same == global)
          return this.WithLocked(global, held => this.Spelled(new RsCall(new RsPath(this.CopyHelper(true)), [held, this.Expression(sourceIndex), this.Expression(targetIndex), this.Expression(count)])));

        var operands = new List<RsStatement>();
        RsPath Bound(string stem, RsExpression value) {
          var name = this.Temporary(stem);
          operands.Add(new RsLet(name, false, null, value));
          return new RsPath(name) { Type = value.Type };
        }
        // A source that is a table under a lock of its own is copied out of it first (#2713).
        var from = source is IrGlobalRef { Global: var table } && table.Type.IsArray && IsLocked(table)
          ? new RsReference(false, Bound("source", this.LockedCopy(table))) { Type = table.Type }
          : (RsExpression)Bound("source", this.Borrow(source, false));
        var (at, to, length) = (Bound("from", this.Expression(sourceIndex)), Bound("to", this.Expression(targetIndex)), Bound("length", this.Expression(count)));
        var copied = this.WithLocked(global, held => this.Spelled(new RsCall(new RsPath(this.CopyHelper(false)), [from, at, held, to, length])));
        return new RsBlockExpression(new RsBlock(operands, copied)) { Type = IrType.Void };
      }

      return this.Spelled(new RsCall(new RsPath(this.CopyHelper(false)), [this.Borrow(source, false), this.Expression(sourceIndex), this.Borrow(target, true), this.Expression(targetIndex), this.Expression(count)]));
    }

    /// <summary>The spelling function of a copy between two arrays, or within one.</summary>
    private string CopyHelper(bool within) {
      var name = within ? "ply_copy_within" : "ply_copy";
      var range = this.RangeHelper();
      this.Spell(name, () => this.SpelledFallible(() => {
        RsExpression Range(string start, string array) => this.Spelled(new RsCall(new RsPath(range), [new RsPath(start), new RsPath("length"), new RsMethodCall(new RsPath(array), "len", [])]));
        if (within)
          return new RsFunction(name, "", [new RsParameter("data", "&mut [T]"), new RsParameter("from", "i32"), new RsParameter("to", "i32"), new RsParameter("length", "i32")], null, new RsBlock([
            new RsLet("source", false, null, Range("from", "data")),
            new RsLet("target", false, null, Range("to", "data")),
            new RsExpressionStatement(new RsMethodCall(new RsPath("data"), "copy_within", [new RsPath("source"), new RsField(new RsPath("target"), "start")]))
          ], null)) { Generics = "<T: Copy>" };

        return new RsFunction(name, "", [new RsParameter("source", "&[T]"), new RsParameter("from", "i32"), new RsParameter("target", "&mut [T]"), new RsParameter("to", "i32"), new RsParameter("length", "i32")], null, new RsBlock([
          new RsLet("from", false, null, Range("from", "source")),
          new RsLet("to", false, null, Range("to", "target")),
          new RsExpressionStatement(new RsMethodCall(new RsIndex(new RsPath("target"), new RsPath("to")), "copy_from_slice", [new RsReference(false, new RsIndex(new RsPath("source"), new RsPath("from")))]))
        ], null)) { Generics = "<T: Copy>" };
      }));
      return name;
    }

    /// <summary>The spelling function <c>ply_range</c>: the range of <c>length</c> elements from <c>start</c> in a sequence of <c>size</c>, which panics with <c>IndexOutOfRange</c> unless it lies inside.</summary>
    private string RangeHelper() {
      const string name = "ply_range";
      this.Spell(name, () => this.SpelledFallible(() => {
        RsExpression Converted(string value) => this.Checked(new RsCall(new RsPath("usize::try_from"), [new RsPath(value)]), IrTrap.IndexOutOfRange);
        var (start, length, size) = (new RsPath("start"), new RsPath("length"), new RsPath("size"));
        var outside = new RsBinary(new RsBinary(length, ">", size), "||", new RsBinary(start, ">", new RsBinary(size, "-", length)));
        return new RsFunction(name, "", [new RsParameter("start", "i32"), new RsParameter("length", "i32"), new RsParameter("size", "usize")], "std::ops::Range<usize>", new RsBlock([
          new RsLet("start", false, null, Converted("start")),
          new RsLet("length", false, null, Converted("length")),
          new RsExpressionStatement(new RsIf(outside, new RsBlock([new RsExpressionStatement(this.Trap(IrTrap.IndexOutOfRange))], null), null))
        ], new RsRange(start, new RsBinary(start, "+", length), false)));
      }));
      return name;
    }

    /// <summary>Whether two array arguments are the same variable, where one of them is written.</summary>
    private bool Aliases(IrExpr first, IrExpr second)
      => first is IrLocalRef { Local: var a } && second is IrLocalRef { Local: var b } && a == b;

    /// <summary>Records that one array is passed twice where it is written, and returns a stand-in.</summary>
    private RsExpression Alias(IrExpr read, IrExpr written) {
      var what = $"views '{((IrLocalRef)read).Local.Name}' and '{((IrLocalRef)written).Local.Name}'";
      if (this._refused.Add(what))
        this._problems.Add(MayAliasDescriptor.At($"{what} may alias and '{((IrLocalRef)written).Local.Name}' is written in {this._construct}; safe Rust cannot express this - provide a no-alias fact or select a copying target profile"));

      return new RsPath("_refused");
    }

    /// <summary>The bytes an endian access reads or writes: the width of its number.</summary>
    private static int Width(IrType type) => type.Kind switch {
      IrTypeKind.F32 => 4,
      IrTypeKind.F64 => 8,
      _ => type.Bits / 8
    };

    /// <summary>
    /// <c>u32::from_le_bytes(d[ply_range(i, 4, d.len())].try_into().expect("4 bytes"))</c>: a number
    /// from the bytes of a <c>u8[]</c>, the lowest or the highest first, the range checked by
    /// <c>ply_range</c>, which traps with an index out of range as the IR does.
    /// </summary>
    private RsExpression EndianLoad(IrIntrinsic load) {
      var width = Width(load.Type);
      var array = this.ArrayTarget(load.Arguments[0]);
      var range = this.Spelled(new RsCall(new RsPath(this.RangeHelper()), [this.Expression(load.Arguments[1]), new RsLiteral(width.ToString(CultureInfo.InvariantCulture)), new RsMethodCall(array, "len", [])]));
      var bytes = new RsMethodCall(new RsMethodCall(new RsIndex(array, range), "try_into", []), "expect", [new RsString($"{width} bytes")]);
      return new RsCall(new RsPath($"{TypeName(load.Type)}::{(load.Op == IrIntrinsicOp.LoadLittle ? "from_le_bytes" : "from_be_bytes")}"), [bytes]) { Type = load.Type };
    }

    /// <summary>
    /// <c>let at = ply_range(i, 4, d.len()); d[at].copy_from_slice(&amp;v.to_le_bytes());</c>: the value
    /// evaluated first, the range checked before any byte is written.
    /// </summary>
    private RsExpression EndianStore(IrIntrinsic store) {
      var statements = new List<RsStatement>();
      var type = store.Arguments[2].Type;
      var width = Width(type);
      var array = this.ArrayTarget(store.Arguments[0], true);
      var index = this.Expression(store.Arguments[1]);
      var value = this.Expression(store.Arguments[2]);
      if (store.Arguments[2] is not (IrLocalRef or IrConst)) {
        var bound = this.Temporary("value");
        statements.Add(new RsLet(bound, false, null, value));
        value = new RsPath(bound) { Type = type };
      }

      var at = this.Temporary("at");
      statements.Add(new RsLet(at, false, null, this.Spelled(new RsCall(new RsPath(this.RangeHelper()), [index, new RsLiteral(width.ToString(CultureInfo.InvariantCulture)), new RsMethodCall(array, "len", [])]))));
      var bytes = new RsMethodCall(this.Receiver(value), store.Op == IrIntrinsicOp.StoreLittle ? "to_le_bytes" : "to_be_bytes", []);
      statements.Add(new RsExpressionStatement(new RsMethodCall(new RsIndex(array, new RsPath(at)), "copy_from_slice", [new RsReference(false, bytes)])));
      return new RsBlockExpression(new RsBlock(statements, null));
    }

    /// <summary><c>Array.Fill</c> and <c>Array.Clear</c>: <c>fill</c> with the value or the zero.</summary>
    private RsExpression ArrayFill(IrIntrinsic fill) {
      var array = fill.Arguments[0];
      var value = fill.Op == IrIntrinsicOp.ArrayClear ? this.Zero(array.Type.Element!) : this.Expression(fill.Arguments[1]);
      return new RsMethodCall(this.ArrayTarget(array, true), "fill", [value]);
    }

    /// <summary>Whether a parameter of a function of the module is a string that may be null, which takes an <c>Option&lt;Vec&lt;u16&gt;&gt;</c>.</summary>
    private bool TakesNullString(string function, int index)
      => this._module.Functions.FirstOrDefault(candidate => candidate.Name == function) is { } target && index < target.Parameters.Count && this._stringNulls.MayBeNull(function, target.Parameters[index]);

    /// <summary>
    /// A call of a function of the module, <c>f(..)</c>. Where an argument after an array the callee writes reads
    /// that array, <c>set(&amp;mut a, 4, get(&amp;a, 4))</c>, the arguments after it are bound first, in their order,
    /// as Rust holds the exclusive borrow from its argument on: <c>{ let value = get(&amp;a, 4); set(&amp;mut a, 4, value) }</c>.
    /// </summary>
    private RsExpression FunctionCall(IrCall call, string callee)
      => this.RowSettledCall(call, settled => new RsCall(new RsPath(callee), settled) { Type = call.Type });

    /// <summary>
    /// A call made of its arguments (<see cref="SettledCall"/>); where one lends a shared list's row (<see cref="SharedRowLent"/>),
    /// the arguments before it are bound first, so that nothing they borrow is held while the row is (#2563).
    /// </summary>
    private RsExpression RowSettledCall(IrCall call, System.Func<IReadOnlyList<RsExpression>, RsExpression> make) {
      var outer = this._rowLent;
      var outerCopies = this._rowCopies;
      this._rowLent = -1;
      this._rowCopies = [];
      var arguments = this.Arguments(call);
      var row = this._rowLent;
      var copies = this._rowCopies;
      this._rowLent = outer;
      this._rowCopies = outerCopies;
      if (row < 0)
        return this.SettledCall(call, arguments, make);

      var bound = arguments.ToList();
      var statements = new List<RsStatement>();
      for (var position = 0; position < row; ++position) {
        if (call.Arguments[position] is IrConst or IrLocalRef)
          continue;

        var name = this.Temporary("value");
        statements.Add(new RsLet(name, false, null, bound[position]));
        bound[position] = new RsPath(name) { Type = call.Arguments[position].Type };
      }

      // Another row of the list only read is copied before the list is borrowed for the one written (#3160).
      foreach (var position in copies) {
        var name = this.Temporary("row");
        statements.Add(new RsLet(name, false, null, this.Vector(call.Arguments[position], false)));
        RsExpression lent = new RsReference(false, new RsPath(name) { Type = call.Arguments[position].Type }) { Type = call.Arguments[position].Type };
        // A parameter that may be null takes it as Some (the nullable key of aead/tiaoxin.js's copyWord).
        bound[position] = this._module.Functions.FirstOrDefault(function => function.Name == call.Function) is { } target
          && this._arrayNulls.MayBeNull(call.Function, target.Parameters[position]) ? new RsCall(new RsPath("Some"), [lent]) { Type = lent.Type } : lent;
      }

      var made = make(bound);
      return statements.Count == 0 ? made : new RsBlockExpression(new RsBlock(statements, made)) { Type = call.Type };
    }

    /// <summary>The arguments after the row lent to the call being written that read another row of the same list, copied first (<see cref="IsOtherRowRead"/>).</summary>
    private IReadOnlyList<int> _rowCopies = [];

    /// <summary>
    /// Whether an argument of a call reads a row of the list another argument lends a row of to be written, at a position that
    /// cannot be the lent one - another constant, or the same variable with another offset, <c>copyWord(T[i], T[i - 1])</c>
    /// (aead/tiaoxin.js, #3160) - to a parameter the callee only reads: a copy of it, which nothing can tell from the row.
    /// </summary>
    private bool IsOtherRowRead(IrCall call, int at, IrExpr list, IrExpr position)
      => call.Arguments[at] is IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var other, var place] } && Equals(other, list)
        && this._arrays.TryGetValue(call.Function, out var callee) && !callee.MutableParameters.Contains(at) && !callee.ResultParameters.Contains(at)
        && !this._arrayNulls.ElementsMayBeNull(list.Type) && Offset(place) is { } read && Offset(position) is { } written
        && read.Local == written.Local && read.By != written.By;

    /// <summary>
    /// A position as a variable and a whole number added to it, <c>i - 1</c>, or a whole number alone, with no variable, seen
    /// through the conversion of a JavaScript number to an index where the variable only ever holds whole numbers
    /// (<see cref="Whole"/>), as the truncation of <c>i - 1</c> and of <c>i</c> would meet for an <c>i</c> between 0 and 1;
    /// <see langword="null"/> for any other.
    /// </summary>
    private (IrLocal? Local, long By)? Offset(IrExpr position) {
      if (position is IrConvert { Operand: { Type.IsFloat: true } number })
        return this.Offset(number) is { } seen && (seen.Local is null || this.Whole(seen.Local, [])) ? seen : null;

      return position switch {
        IrConst { Type.IsFloat: true } constant => Integral(constant) is { } value ? (null, value) : null,
        IrConst constant => (null, constant.Value),
        IrLocalRef reference => (reference.Local, 0),
        IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract, Left: IrLocalRef reference, Right: IrConst constant } binary
          => (constant.Type.IsFloat ? Integral(constant) : constant.Value) is { } by ? (reference.Local, binary.Op == IrBinaryOp.Add ? by : -by) : null,
        _ => null
      };
    }

    /// <summary>The value of a floating point constant that is a whole number of an index's range; <see langword="null"/> for any other.</summary>
    private static long? Integral(IrConst constant)
      => IrOperators.Float(constant.Type, constant.Value) is var value && Math.Floor(value) == value && Math.Abs(value) < int.MaxValue ? (long)value : null;

    /// <summary>
    /// Whether a variable of the function being written holds only whole numbers: of an integer type, or a local of a floating
    /// point type every declaration and assignment of which gives it a whole number and every step of which adds or takes one.
    /// </summary>
    private bool Whole(IrLocal local, HashSet<IrLocal> visiting) {
      if (!local.Type.IsFloat)
        return true;
      if (this._function.Parameters.Contains(local))
        return false;
      // A variable met again on the way, i = i - 1, is taken as whole: every value it is ever given is, if it is.
      if (!visiting.Add(local))
        return true;

      return ArrayOwnership.Statements(this._function.Body).All(statement => statement switch {
        IrDeclare { Local: var declared, Initializer: var value } when declared == local => value is not null && this.WholeValue(value, visiting),
        IrAssign { Local: var assigned, Value: var value } when assigned == local => this.WholeValue(value, visiting),
        _ => true
      }) && !IrTree.Nodes(this._function.Body).Any(node => node is IrBind bound && bound.Local == local || node is IrLambda lambda && lambda.Captures.Contains(local));
    }

    /// <summary>Whether a value is a whole number: an integer converted, a whole constant, such a variable, or a sum, a difference or a product of them.</summary>
    private bool WholeValue(IrExpr value, HashSet<IrLocal> visiting) => value switch {
      IrConst { Type.IsFloat: true } constant => Integral(constant) is not null,
      IrConst => true,
      IrConvert { Operand.Type.IsInteger: true } => true,
      IrLocalRef { Local: var other } => this.Whole(other, visiting),
      IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply } binary => this.WholeValue(binary.Left, visiting) && this.WholeValue(binary.Right, visiting),
      _ => !value.Type.IsFloat
    };

    /// <summary>
    /// Whether nothing else of the statement a call stands in may read a list or call anything while the call holds a list's guard,
    /// which lives to the end of the statement: the call is the statement, or the value - a number, a truth value - given a variable
    /// in an expression of variables and constants (#2563).
    /// </summary>
    private bool StandsAlone(IrCall call) {
      if (this._statement is IrExprStmt { Expression: var standing } && ReferenceEquals(standing, call))
        return true;
      if (call.Type.IsArray || call.Type.IsCollection || call.Type.IsObject || call.Type.IsString
          || this._statement is not (IrAssign { Local.Type.IsArray: false } or IrDeclare { Local.Type.IsArray: false }))
        return false;

      var within = new HashSet<IrExpr>(IrTree.Nodes(call), ReferenceEqualityComparer.Instance);
      return IrTree.Nodes(this._statement).OfType<IrExpr>().Where(node => !within.Contains(node))
        .All(node => node is not (IrCollection or IrCall or IrMethodCall or IrInvoke or IrFieldLoad or IrArrayLoad or IrStep));
    }

    /// <summary>The position of the argument of the call being written that lends a shared list's row (<see cref="SharedRowLent"/>), or -1.</summary>
    private int _rowLent = -1;

    /// <summary>A call made of its arguments, those that read an array it writes after the array bound first (<see cref="ReadAfterWritten"/>).</summary>
    private RsExpression SettledCall(IrCall call, IReadOnlyList<RsExpression> written, System.Func<IReadOnlyList<RsExpression>, RsExpression> make) {
      var later = this.ReadAfterWritten(call);
      if (later.Count == 0)
        return make(written);

      var arguments = written.ToList();
      var statements = new List<RsStatement>();
      foreach (var position in later) {
        var name = RustNames.Unique(["value"], name => name, this._taken)[0];
        statements.Add(new RsLet(name, false, null, arguments[position]));
        arguments[position] = new RsPath(name) { Type = call.Arguments[position].Type };
      }

      var made = make(arguments);
      // Before the 2024 edition the guard of a cell the block's value takes lives on to the end of the statement, whose rest may read the cell.
      if (this._profile.Edition < 2024 && call.Type != IrType.Void && call.Arguments.Any(argument => argument is IrFieldLoad { Type.IsArray: true })) {
        var result = this.Temporary("result");
        statements.Add(new RsLet(result, false, null, made));
        made = new RsPath(result) { Type = call.Type };
      }

      return new RsBlockExpression(new RsBlock(statements, made)) { Type = call.Type };
    }

    /// <summary>
    /// The arguments of a call to bind before it: those after the first array variable or field the callee writes, where one
    /// of them reads that variable, but for variables and constants, which nothing changes in between. Only scalars move,
    /// and only past arguments that are variables or constants, so nothing runs in another order; none otherwise.
    /// </summary>
    private List<int> ReadAfterWritten(IrCall call) {
      if (!this._arrays.TryGetValue(call.Function, out var callee))
        return [];

      // The array of a variable, or of a field of an object in a cell, whose guard the borrow holds as long.
      bool Lent(IrExpr argument) => argument is IrLocalRef { Type.IsArray: true }
        || argument is IrFieldLoad { Type.IsArray: true, Target: IrLocalRef { Type.IsObject: true } owner } && !this.IsPlain(owner.Type);
      var written = Enumerable.Range(0, call.Arguments.Count).FirstOrDefault(index => callee.MutableParameters.Contains(index) && Lent(call.Arguments[index]), -1);
      if (written < 0)
        return [];

      // A field is read where it is loaded, and wherever a call may reach it.
      bool Reads(IrExpr node) => call.Arguments[written] switch {
        IrLocalRef array => node is IrLocalRef reference && reference.Local == array.Local,
        var field => node is IrFieldLoad load && load.Field == ((IrFieldLoad)field).Field || node is IrMethodCall or IrInvoke
          || node is IrCall other && (this.FieldsTouched(other.Function) is not { } fields || fields.Contains(((IrFieldLoad)field).Field))
      };
      var after = Enumerable.Range(written + 1, call.Arguments.Count - written - 1).ToList();
      var reads = after.Any(index => IrTree.Nodes(call.Arguments[index]).Any(Reads));
      var settled = call.Arguments.Take(written).All(argument => argument is IrConst or IrLocalRef);
      var scalars = after.All(index => call.Arguments[index] is IrConst || call.Arguments[index].Type.IsNumeric || call.Arguments[index].Type.Representation == IrType.Bool);
      return reads && settled && scalars ? [.. after.Where(index => call.Arguments[index] is not (IrConst or IrLocalRef))] : [];
    }

    /// <summary>The arguments of a call: an array borrowed as the callee's parameter takes it, refused where one array is passed twice and written.</summary>
    private IReadOnlyList<RsExpression> Arguments(IrCall call) {
      if (!this._arrays.TryGetValue(call.Function, out var callee))
        return [.. call.Arguments.Select((argument, index) => argument.Type.IsLazySequence ? this.SequenceArgument(call, argument)
          : argument.Type.IsObject ? this.ObjectArgument(call.Function, index, argument)
          : argument.Type.IsCollection ? this.CollectionGiven(call.Function, index, argument)
          : argument.Type.IsVariant ? this.VariantArgument(call.Function, index, argument)
          : this.Argument(argument))];

      var arguments = new List<RsExpression>();
      for (var index = 0; index < call.Arguments.Count; ++index) {
        var argument = call.Arguments[index];
        if (argument.Type.IsLazySequence) {
          arguments.Add(this.SequenceArgument(call, argument));
          continue;
        }

        if (argument.Type.IsObject) {
          arguments.Add(this.ObjectArgument(call.Function, index, argument));
          continue;
        }

        if (this.OverlapsWritten(call, index, callee)) {
          arguments.Add(this.Refuse("a call given a view and the array it is of, one of which it writes"));
          continue;
        }

        if (argument.Type.IsView) {
          arguments.Add(this.ViewSource(argument, this.ViewParameterWritten(call.Function, index)));
          continue;
        }

        if (argument.Type.IsPointer) {
          arguments.AddRange(this.PointerArgument(argument, callee.MutablePointers.Contains(index)));
          continue;
        }

        if (argument.Type.IsCollection) {
          arguments.Add(this.CollectionGiven(call.Function, index, argument));
          continue;
        }

        if (argument.Type.IsVariant) {
          arguments.Add(this.VariantArgument(call.Function, index, argument));
          continue;
        }

        if (!argument.Type.IsArray && !argument.Type.IsString) {
          arguments.Add(this.Argument(argument));
          continue;
        }

        if (argument.Type.IsString) {
          arguments.Add(this.TakesNullString(call.Function, index) ? this.NullableStringValue(argument) : this.StringArgument(argument));
          continue;
        }

        // A variable moved in, which the call gives back to it (#3165).
        if (callee.MovedParameters.Contains(index) && argument is IrLocalRef { Local: var moved }) {
          arguments.Add(new RsPath(this._locals[moved]) { Type = argument.Type });
          continue;
        }

        if (this._module.Functions.FirstOrDefault(function => function.Name == call.Function) is { } target && index < target.Parameters.Count
          && this._arrayNulls.MayBeNull(call.Function, target.Parameters[index])) {
          arguments.Add(callee.MutableParameters.Contains(index) ? this.SharedRowLent(call, index, true) ?? this.WrittenNullableArgument(argument)
            : callee.ResultParameters.Contains(index) ? this.NullableArray(argument, true) : this.LentNullableArray(argument));
          continue;
        }

        var mutable = callee.MutableParameters.Contains(index);
        var other = call.Arguments.Select((value, position) => (value, position))
          .FirstOrDefault(pair => pair.position != index && pair.value.Type.IsArray && (mutable || callee.MutableParameters.Contains(pair.position)) && this.Aliases(argument, pair.value));
        if (other.value is not null) {
          arguments.Add(mutable ? this.Alias(other.value, argument) : this.Alias(argument, other.value));
          continue;
        }

        arguments.Add((mutable ? this.SharedRowLent(call, index, false) : null) ?? this.Borrow(mutable ? argument : this.Uncopied(argument, call.Arguments), mutable));
      }

      return arguments;
    }

    /// <summary>
    /// The array a whole copy is made of, where the copy is only lent to a callee that reads it (clippy's
    /// <c>unnecessary_to_owned</c>, asymmetric/hawk.js's <c>instance.Feed(Array.from(block))</c>): a variable the
    /// function owns or borrows, which nothing but its own name reaches - no field's, no shared one, none
    /// that may be null - and that no other argument of the call names, so nothing can write it while the
    /// callee reads it. Any other argument as it is.
    /// </summary>
    private IrExpr Uncopied(IrExpr argument, IReadOnlyList<IrExpr> siblings) {
      if (argument is not IrIntrinsic { Op: IrIntrinsicOp.ViewToArray, Arguments: [IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [IrLocalRef { Local: var local } original] }] }
        || original.Type != argument.Type || this.IsFieldAlias(local) || this._takenAliases.Contains(local) || this.IsNullableArray(original))
        return argument;

      var named = siblings.Where(sibling => !ReferenceEquals(sibling, argument)).SelectMany(IrTree.Nodes).Any(node => node is IrLocalRef { Local: var other } && other == local);
      return named ? argument : original;
    }

    /// <summary>
    /// The row of a shared list lent to a parameter the callee writes through, borrowed for the call
    /// statement: <c>ply_list_row_mut(&amp;mut rows.borrow_mut(), i)</c>, the position read in the helper
    /// once the list is borrowed (#2551) - the guard is a temporary of the statement. Only where nothing else
    /// of the call can reach the list while it is borrowed: the callee touches no field of the list's type nor one that may hold it, the call stands as a
    /// statement of its own and returns no borrow of the row, the arguments before the row are scalars, bound
    /// first (<see cref="FunctionCall"/>), and those after it read no list nor call anything. <see langword="null"/> otherwise.
    /// </summary>
    private RsExpression? SharedRowLent(IrCall call, int index, bool nullable) {
      if (call.Arguments[index] is not IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, var position] } element
          || !this.IsSharedCollection(list.Type) || !IsFieldPath(list)
          || this.FieldsTouched(call.Function) is not { } touched || touched.Any(field => field.Type == list.Type || field.Type.IsObject || field.Type.IsCollection && field.Type.Element is { } element && (element.IsObject || element.IsCollection))
          || this._arrays.TryGetValue(call.Function, out var callee) && callee.ResultParameters.Contains(index)
          || !this.StandsAlone(call)
          || this._rowLent >= 0
          || call.Arguments.Take(index).Any(other => other is not (IrConst or IrLocalRef) && !(other.Type.IsNumeric || other.Type.IsBigInt || other.Type.Representation == IrType.Bool))
          || call.Arguments.Skip(index + 1).Where((other, offset) => !this.IsOtherRowRead(call, index + 1 + offset, list, position)).Append(position)
            .Any(other => IrTree.Nodes(other).Any(node => node is IrCollection or IrCall or IrMethodCall or IrInvoke or IrStep or IrFieldLoad { Type.IsCollection: true })))
        return null;

      this._rowLent = index;
      this._rowCopies = [.. Enumerable.Range(index + 1, call.Arguments.Count - index - 1).Where(at => this.IsOtherRowRead(call, at, list, position))];

      var row = this.HelperCall("ply_list_row_mut", element.Type, [new RsReference(true, this.CollectionPlace(list, true)), this.Expression(position)]);
      if (nullable)
        return new RsMethodCall(row, "as_deref_mut", []) { Type = element.Type };
      return this._arrayNulls.ElementsMayBeNull(list.Type) ? this.NonNullMut(new RsUnary("*", row) { Type = element.Type }) : row;
    }

  }

}
