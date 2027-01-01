using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript.Inference;

/// <summary>
/// The types of JavaScript's array callbacks (#1329): the callback of <c>map</c>, <c>filter</c>,
/// <c>forEach</c>, <c>some</c>, <c>every</c>, <c>find</c>, <c>findIndex</c> and <c>flatMap</c> takes
/// the element, its index and the array; that of <c>reduce</c> and <c>reduceRight</c> the accumulator
/// before them; a comparator of <c>sort</c> two elements. What each method yields follows from the
/// result of its callback.
/// </summary>
internal sealed partial class TypeInference {

  /// <summary>The calls of map, filter and flatMap whose new array changes its length: each is a list (#1328).</summary>
  private readonly HashSet<CallExpression> _grownCalls = [];

  /// <summary>The new array of a call of map, filter or flatMap: a list where the place it goes to is one.</summary>
  private JsType Made(CallExpression call, JsType element) => this._grownCalls.Contains(call) ? JsType.ListOf(element) : JsType.ArrayOf(element, true);

  /// <summary>Makes the new array of a call of map, filter or flatMap a list; says whether it was not one yet.</summary>
  private bool GrowCall(Node source)
    => source is CallExpression call && (this.CallbackCall(call) is (_, "map" or "filter" or "flatMap") || this.LengthFrom(call) is not null)
      && this._grownCalls.Add(call) && this.Forget();

  /// <summary>
  /// The length and the callback of <c>Array.from({ length: n }, f)</c> (#2392), the array ECMA-262 §23.1.2.1
  /// makes of an object with a length and no elements, <c>f(undefined, i)</c> at every index; <see langword="null"/>
  /// for any other call.
  /// </summary>
  public (Node Length, Node Callback)? LengthFrom(CallExpression call)
    => this.Names.Builtin(call) == "Array.from"
      && call.Arguments is [ObjectExpression { Properties: [Property { Computed: false, Method: false, Kind: PropertyKind.Init, Key: Identifier { Name: "length" }, Value: var length }] }, not SpreadElement and var callback]
      ? (length, callback) : null;

  /// <summary>
  /// The index the callback of <c>Array.from({ length: n }, f)</c> takes: of the narrowest unsigned type that
  /// holds every index below an integer length, a 32-bit integer for any other.
  /// </summary>
  private JsType FromIndex(Node length)
    => this.Of(length) is { IsInteger: true, High: var high } ? high <= 256 ? JsType.Of(IrType.U8) : high <= 65536 ? JsType.Of(IrType.U16) : JsType.I32 : JsType.I32;

  /// <summary>Whether the callback of <c>Array.from({ length: n }, f)</c> reads its first parameter, the element, which is <c>undefined</c>.</summary>
  public bool ReadsElement(CallExpression call)
    => this.LengthFrom(call) is var (_, callback) && this.Of(callback) is { Kind: JsKind.Function } function
      && function.Callable!.Members.Any(member => this.ModelOf(member).Parameters is [var element, ..] && element.Uses.Count > 0);

  /// <summary>Forgets every type computed from the old types; always true.</summary>
  private bool Forget() {
    this._known.Clear();
    return true;
  }

  /// <summary>The methods of an array that call a function given as their first argument.</summary>
  public static bool IsCallbackMethod(string method)
    => method is "map" or "filter" or "forEach" or "some" or "every" or "find" or "findIndex" or "flatMap" or "reduce" or "reduceRight" or "sort";

  /// <summary>The array a call of a callback method is made on, with the method; <see langword="null"/> for any other call.</summary>
  private (JsType Array, string Method)? CallbackCall(CallExpression call)
    => call.Callee is MemberExpression { Computed: false, Property: Identifier { Name: var method } } member && IsCallbackMethod(method)
      && this.Of(member.Object) is { Kind: JsKind.Array, IsView: false, Element: not null } array
      ? (array, method) : null;

  /// <summary>An element as a callback receives it: a binary32 element is read as the double it is.</summary>
  private static JsType Read(JsType array) => array.Element!.Float == 32 ? JsType.F64 : array.Element!;

  /// <summary>What the callback of a call returns, joined over every function its value may be; unknown for no function.</summary>
  private JsType CallbackResult(CallExpression call) => call.Arguments.Count > 0 ? this.CallbackResult(call.Arguments[0]) : JsType.Unknown;

  /// <summary>What a function value returns, joined over every function it may be; unknown for no function.</summary>
  private JsType CallbackResult(Node given)
    => this.Of(given) is { Kind: JsKind.Function } function
      ? function.Callable!.Members.Select(member => this.ResultOf(this.ModelOf(member))).Aggregate(JsType.Join)
      : JsType.Unknown;

  /// <summary>The accumulator of <c>reduce</c>: the initial value, or the first element, joined with what the callback returns.</summary>
  private JsType Accumulator(CallExpression call, JsType array)
    => JsType.Join(call.Arguments.Count > 1 ? this.Of(call.Arguments[1]) : Read(array), this.CallbackResult(call));

  /// <summary>The type of a call of a callback method, or <see langword="null"/> for any other call.</summary>
  private JsType? CallbackType(CallExpression call) {
    // A callback of only literals makes elements of no width of their own, which take the type of the place they go to.
    if (this.LengthFrom(call) is var (_, callback))
      return this.Made(call, this.Of(callback) is { Kind: JsKind.Function } function
        && function.Callable!.Members.Select(member => this.ModelOf(member).Result).ToList() is var results && results.All(result => result is { IsInteger: true, IsLiteral: true })
        ? results.Aggregate(JsType.Join) : this.CallbackResult(callback));

    if (this.CallbackCall(call) is not var (array, method))
      return null;

    return method switch {
      "map" => this.Made(call, this.CallbackResult(call)),
      "filter" => this.Made(call, array.Element!),
      "flatMap" => this.Made(call, this.CallbackResult(call) is { Kind: JsKind.Array, Element: { } inner } ? inner : JsType.Unknown),
      "forEach" => JsType.UndefinedValue,
      "some" or "every" => JsType.Boolean,
      "find" => JsType.Join(Read(array), JsType.UndefinedValue),
      "findIndex" => JsType.I32,
      "sort" => array,
      _ => this.Accumulator(call, array)
    };
  }

  /// <summary>
  /// Lets a callback of an array method take what the method passes it: the element, its index and
  /// the array - the accumulator before them for <c>reduce</c>, two elements for a comparator of
  /// <c>sort</c> - as far as its parameters reach. Says whether a type changed.
  /// </summary>
  private bool Callback(CallExpression call, int index) {
    if (this.LengthFrom(call) is var (length, callback))
      return index == 1 && this.Of(callback) is { Kind: JsKind.Function } called && this.Pass(called, [JsType.UndefinedValue, this.FromIndex(length)], callback);

    if (index != 0 || this.CallbackCall(call) is not var (array, method) || this.Of(call.Arguments[0]) is not { Kind: JsKind.Function } function)
      return false;

    var element = Read(array);
    JsType[] passed = method switch {
      "reduce" or "reduceRight" => [this.Accumulator(call, array), element, JsType.I32, array],
      "sort" => [element, element],
      _ => [element, JsType.I32, array]
    };
    return this.Pass(function, passed, call.Arguments[0]);
  }

  /// <summary>
  /// Lets every function a value may be take what a method passes it, as far as its parameters reach. A
  /// parameter of <c>undefined</c> that nothing reads takes no type of its own: a 32-bit integer stands in. Says whether a type changed.
  /// </summary>
  private bool Pass(JsType function, JsType[] passed, Node given) {
    var changed = false;
    foreach (var member in function.Callable!.Members.ToList()) {
      var parameters = this.ModelOf(member).Parameters;
      for (var at = 0; at < parameters.Count && at < passed.Length; ++at)
        if (parameters[at] is { Declared: null } parameter)
          changed |= this.Pass(parameter, passed[at] == JsType.UndefinedValue && parameter.Uses.Count == 0 ? JsType.I32 : passed[at], given);
    }

    return changed;
  }

}
