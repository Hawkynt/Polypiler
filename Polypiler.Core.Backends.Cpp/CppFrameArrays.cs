using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The arrays C++ keeps in the frames of its functions (#4038, #4041): a new array, or a new list, of a known number of
/// numbers whose every use works with the elements where they are, and the memory of a <c>stackalloc</c> of a known
/// length. It is a <c>std::array</c>, which asks for no memory and whose length the compiler knows. The places it flows
/// between - variables, and the parameters and results of functions only the module calls - are the ones
/// <see cref="CppForm"/> unites: all of them are arrays of one length, or none is. The rules are those of O0340: a
/// function that may call itself keeps its arrays on the heap, and all arrays of a function fit into
/// <see cref="MaxFrameBytes"/>.
/// </summary>
internal sealed class CppFrameArrays {

  /// <summary>The most bytes the arrays of one function take: one page, the step in which a stack grows.</summary>
  public const int MaxFrameBytes = 4096;

  /// <summary>Room a function needs in its frame: for the memory of a <c>stackalloc</c>, or for a container of a form.</summary>
  private readonly record struct Room(IrDeclare? Stack, CppForm? Form);

  /// <summary>The number of elements of the memory in the frame, by the <c>stackalloc</c>.</summary>
  private readonly Dictionary<IrDeclare, int> _stacks = new(ReferenceEqualityComparer.Instance);

  private readonly CppTables _tables;
  private readonly CppForms _forms;
  private readonly HashSet<string> _functions;

  /// <summary>What needs room in each function, in the order of its statements.</summary>
  private readonly List<(IrFunction Function, List<Room> Rooms)> _rooms = [];

  /// <summary>The number of elements every container of a form is made with.</summary>
  private readonly Dictionary<CppForm, int> _lengths = [];

  /// <summary>The forms of the containers that stay on the heap.</summary>
  private readonly HashSet<CppForm> _heap = [];

  /// <summary>The forms of the variables that are given another container after they are declared.</summary>
  private readonly HashSet<CppForm> _replaced = [];

  /// <summary>The forms of the containers something walks over or has a view of: it goes on with the one it began with.</summary>
  private readonly HashSet<CppForm> _walked = [];

  /// <summary>The function that is looked at.</summary>
  private string _name = "";

  /// <summary>Finds the arrays of a module and gives their forms the length.</summary>
  /// <param name="module">The module as it is written.</param>
  /// <param name="tables">Its constants, which take no part of a frame.</param>
  /// <param name="forms">The forms of its places.</param>
  public CppFrameArrays(IrModule module, CppTables tables, CppForms forms) {
    (this._tables, this._forms) = (tables, forms);
    this._functions = [.. module.Functions.Select(function => function.Name)];
    var known = CppWordFacts.Internal(module);
    foreach (var function in module.Functions)
      this.Add(function, known.ContainsKey(function.Name));

    foreach (var form in forms.Members.Concat(forms.Every.SelectMany(form => form.All.Skip(1))))
      this.Leave(form);
    this._heap.UnionWith(this._lengths.Keys.Where(form => form.IsShared || this.BytesOf(form) > MaxFrameBytes));
    this._heap.UnionWith(this._replaced.Intersect(this._walked));
    this.LeaveRecursive(module);
    while (!this.Fits()) {
    }

    foreach (var (form, length) in this._lengths)
      if (!this._heap.Contains(form))
        form.Fix(length);
  }

  /// <summary>The number of elements of the memory in the frame a <c>stackalloc</c> takes, or <see langword="null"/>.</summary>
  /// <param name="declare">The statement that declares its view or pointer.</param>
  public int? LengthOf(IrDeclare declare) => this._stacks.TryGetValue(declare, out var length) ? length : null;

  /// <summary>Whether an expression makes an array or a list a <c>std::array</c> can be.</summary>
  /// <param name="expression">The expression.</param>
  public static bool IsMade(IrExpr expression) => expression is IrNewArray { Length: IrConst } || Elements(expression).Count > 0;

  /// <summary>The elements a new array or list is written with; none for one of zeros.</summary>
  /// <param name="value">The new array or list.</param>
  public static IReadOnlyList<IrExpr> Elements(IrExpr? value) => value switch {
    IrIntrinsic { Op: IrIntrinsicOp.ArrayOf, Arguments: var elements } => elements,
    IrCollection { Op: IrCollectionOp.ListOf, Arguments: var elements } => elements,
    IrCollection { Op: IrCollectionOp.ListFromArray, Arguments: [IrIntrinsic { Op: IrIntrinsicOp.ArrayOf, Arguments: var elements }] } => elements,
    _ => []
  };

  /// <summary>The number of elements of a new array or list, 0 where it is not known.</summary>
  private static long Count(IrExpr? value) => value switch {
    IrNewArray { Length: IrConst { Value: var length } } => length,
    IrIntrinsic { Op: IrIntrinsicOp.StackAlloc, Arguments: [IrConst { Value: var length }] } => length,
    _ => Elements(value).Count
  };

  private static bool IsArray(IrType type) => type is { IsArray: true } or { IsList: true } && IsNumber(type.Element!);

  private static bool IsNumber(IrType type) => type.IsEnum || type.IsNumeric || type.Representation == IrType.Bool;

  private static long Bytes(IrType element, long length) => length * element.Integral.Kind switch {
    IrTypeKind.F32 => 4,
    IrTypeKind.F64 => 8,
    _ => Math.Max(8, element.Integral.Bits) / 8
  };

  // ---- what the functions do with their arrays ----

  private void Leave(CppForm? form) {
    if (form is not null)
      this._heap.Add(form.Whole);
  }

  private CppForm? FormOf(IrExpr expression) => expression is IrLocalRef { Local: var local } ? this._forms.Of(this._name, local) : this._forms.Of(this._name, expression);

  private void Add(IrFunction function, bool isInternal) {
    this._name = function.Name;
    var rooms = new List<Room>();
    this._rooms.Add((function, rooms));
    foreach (var captured in CppInPlace.Captured(function.Body))
      this.Leave(this._forms.Of(function.Name, captured));

    var isOpen = !isInternal || function.IsAsync || IrSequences.IsIterator(function);
    if (isOpen)
      this.Leave(this._forms.ResultOf(function));
    foreach (var (parameter, mode) in function.Parameters.Zip(this._forms.Modes(function)).Where(parameter => IsArray(parameter.First.Type)))
      if (isOpen || parameter.IsReference)
        this.Leave(this._forms.Of(function.Name, parameter));
      else if (mode == ParamMode.Value)
        rooms.Add(new(null, this._forms.Of(function.Name, parameter)!.Whole));

    this.Block(function.Body, rooms);
  }

  private void Block(IrBlock block, List<Room> rooms) {
    foreach (var statement in block.Statements)
      this.Statement(statement, rooms);
  }

  private void Statement(IrStmt statement, List<Room> rooms) {
    switch (statement) {
      case IrDeclare { Initializer: IrIntrinsic { Op: IrIntrinsicOp.StackAlloc } memory } stack when Count(memory) is > 0 and <= MaxFrameBytes:
        rooms.Add(new(stack, null));
        break;
      case IrDeclare { Local: var local } when IsArray(local.Type):
        var form = this._forms.Of(this._name, local)!.Whole;
        rooms.Add(new(null, form));
        if (this._tables.Holds(this._name, local))
          this.Leave(form);
        break;
      case IrAssign { Local: var local } when IsArray(local.Type):
        this._replaced.Add(this._forms.Of(this._name, local)!.Whole);
        break;
      case IrForEachCollection { Collection: var walked } when IsArray(walked.Type):
        this.Walk(walked);
        break;
    }

    foreach (var expression in IrTree.Expressions(statement))
      this.Expression(expression, rooms, statement is IrDeclare or IrAssign or IrReturn or IrExprStmt or IrForEachCollection || (statement is IrStore store && ReferenceEquals(expression, store.Array)), statement is IrDeclare or IrReturn);
    foreach (var block in IrTree.Blocks(statement))
      this.Block(block, rooms);
  }

  private void Walk(IrExpr array) {
    if (this.FormOf(array) is { } form)
      this._walked.Add(form.Whole);
  }

  /// <summary>Looks at an expression.</summary>
  /// <param name="expression">The expression.</param>
  /// <param name="rooms">What needs room in the function.</param>
  /// <param name="isWork">Whether what is around it works with the elements of an array, or gives the array to a place that has a form.</param>
  /// <param name="hasPlace">Whether its value is made in a variable, or in the result of the function.</param>
  private void Expression(IrExpr expression, List<Room> rooms, bool isWork, bool hasPlace) {
    if (IsArray(expression.Type) && this.FormOf(expression)?.Whole is { } form) {
      if (!isWork || !this.IsFollowed(expression))
        this._heap.Add(form);
      else if (IsMade(expression) && !(Count(expression) is > 0 and <= MaxFrameBytes and var count && (this._lengths.TryAdd(form, (int)count) || this._lengths[form] == count)))
        this._heap.Add(form);
      if (!hasPlace && (IsMade(expression) || expression is IrCall or IrMethodCall))
        rooms.Add(new(null, form));
    }

    switch (expression) {
      case IrLambda lambda:
        this.Block(lambda.Body, rooms);
        return;
      case IrBlockValue block:
        this.Block(block.Body, rooms);
        this.Expression(block.Value, rooms, isWork, hasPlace);
        return;
      // Whoever has the address of an element, or a reference to it, has the array.
      case IrRef { Place: var place } when IrTree.Operands(place) is [var array, ..] && IsArray(array.Type):
        this.Leave(this.FormOf(array));
        break;
      case IrIntrinsic { Op: IrIntrinsicOp.AddressOf, Arguments: [var place, ..] } when IrTree.Operands(place) is [var array, ..] && IsArray(array.Type):
        this.Leave(this.FormOf(array));
        break;
      case IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [var viewed, ..] } when IsArray(viewed.Type):
        this.Walk(viewed);
        break;
    }

    var operands = IrTree.Operands(expression);
    for (var index = 0; index < operands.Count; ++index)
      this.Expression(operands[index], rooms, this.IsWork(expression, index), hasPlace && expression is IrConditional);
  }

  /// <summary>Whether the form of an expression says all of the array it gives: a variable, a new array, a call of a function of the module or a choice of those.</summary>
  private bool IsFollowed(IrExpr expression) => expression is IrLocalRef or IrConditional or IrBlockValue || IsMade(expression) || this.IsOfModule(expression);

  private bool IsOfModule(IrExpr call) => CppWordFacts.Callee(call) is { } name && this._functions.Contains(name);

  /// <summary>Whether a node works with the elements of the array that is its operand, or passes the array on.</summary>
  private bool IsWork(IrExpr node, int operand) => node switch {
    IrCall or IrMethodCall => this.IsOfModule(node),
    IrConditional => operand > 0,
    _ when operand > 0 => false,
    IrArrayLoad or IrArrayLength => true,
    IrCollection { Op: IrCollectionOp.ListCount or IrCollectionOp.ListGet or IrCollectionOp.ListSet } => true,
    IrIntrinsic {
      Op: IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig or IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear
    } => true,
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Type.IsMemory: false } => true,
    _ => false
  };

  // ---- the room in the frames ----

  private long BytesOf(CppForm form) => Bytes(form.Type.Element!, this._lengths[form]);

  private bool IsInFrame(CppForm form) => this._lengths.ContainsKey(form) && !this._heap.Contains(form);

  /// <summary>Leaves the arrays of the functions that may call themselves on the heap.</summary>
  private void LeaveRecursive(IrModule module) {
    var calls = new CppCalledWrites(module);
    foreach (var (function, rooms) in this._rooms)
      if (rooms.Any(room => room.Stack is not null || this.IsInFrame(room.Form!)) && (calls.Reached(function.Body.Statements) is not { } reached || reached.Contains(function.Name))) {
        this._heap.UnionWith(rooms.Select(room => room.Form).OfType<CppForm>());
        rooms.Clear();
      }
  }

  /// <summary>Whether the arrays of each function fit into its frame; the first one that does not stays on the heap, in every function.</summary>
  private bool Fits() {
    this._stacks.Clear();
    foreach (var (_, rooms) in this._rooms) {
      long free = MaxFrameBytes;
      foreach (var (stack, form) in rooms) {
        if (form is not null && !this.IsInFrame(form))
          continue;

        var size = form is not null ? this.BytesOf(form) : Bytes(stack!.Local.Type.Element!, Count(stack.Initializer));
        if (size <= free) {
          free -= size;
          if (stack is not null)
            this._stacks[stack] = (int)Count(stack.Initializer);
        } else if (form is not null) {
          this._heap.Add(form);
          return false;
        }
      }
    }

    return true;
  }

}
