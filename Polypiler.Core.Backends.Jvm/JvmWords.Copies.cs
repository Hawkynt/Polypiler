using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

internal static partial class JvmWords {

  /// <summary>
  /// The most nodes of a function that gets a copy: what a helper of a hash or a generator has, so that the copies stay
  /// small beside the class.
  /// </summary>
  internal const int CopyLimit = 200;

  /// <summary>The most nodes of a function that takes or gives an array, as the compression of a hash does: of BLAKE2b it has 287 (#3420).</summary>
  internal const int ArrayCopyLimit = 500;

  /// <summary>
  /// Gives a function that others than the module can call a copy for the calls inside the module (#3400): of the copy
  /// every argument is known, so it can take and give words, while the function itself keeps its signature. A method has
  /// one too (#3558): a function of the module whose first parameter is the object, for the calls that select the
  /// method itself, no override of it, on an object that is there for sure - the one the caller was called on - and
  /// for those of a static method.
  /// </summary>
  private sealed class Copies : Mapper {

    /// <summary>The copies by the functions they are of.</summary>
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);

    /// <summary>The methods by their functions, without the constructors.</summary>
    private readonly Dictionary<string, IrMethod> _methods;

    /// <summary>The function whose body is rebuilt, where that is no copy.</summary>
    private string? _original;

    /// <summary>The constructors and the methods that are called on an object.</summary>
    private readonly HashSet<string> _instances;

    /// <summary>The object the method whose body is looked at was called on; <see langword="null"/> in any other function.</summary>
    private IrLocal? _receiver;

    /// <summary>Chooses the functions.</summary>
    /// <param name="module">The module.</param>
    /// <param name="facts">What is known of its functions; nothing has to be found yet.</param>
    public Copies(IrModule module, JvmWordFacts facts) {
      var names = module.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
      var types = module.Types.OfType<IrClassType>().ToList();
      this._methods = types.SelectMany(type => type.Methods).ToDictionary(method => method.Function, StringComparer.Ordinal);
      this._instances = types.SelectMany(type => type.Constructors.Select(constructor => constructor.Function)).Concat(this._methods.Values.Where(method => !method.IsStatic).Select(method => method.Function)).ToHashSet(StringComparer.Ordinal);
      var called = new HashSet<string>(StringComparer.Ordinal);
      foreach (var function in module.Functions) {
        this._receiver = this.ReceiverOf(function);
        called.UnionWith(IrTree.Nodes(function.Body).Select(this.Called).OfType<string>().Where(name => name != function.Name));
      }

      foreach (var function in module.Functions) {
        if (!called.Contains(function.Name) || facts.IsOwn(function.Name) || !HasBigInt(function) || CallsBase(function) || IrTree.Nodes(function.Body).Skip(HasArray(function) ? ArrayCopyLimit : CopyLimit).Any())
          continue;

        var name = (this._methods.TryGetValue(function.Name, out var method) ? method.Name : function.Name) + "$word";
        while (!names.Add(name))
          name += "$";
        this._names.Add(function.Name, name);
      }
    }

    /// <summary>Whether no function has a copy.</summary>
    public bool IsEmpty => this._names.Count == 0;

    private IrLocal? ReceiverOf(IrFunction function) => this._instances.Contains(function.Name) ? function.Parameters[0] : null;

    /// <summary>The function an expression calls, where a copy could take its place; <see langword="null"/> for none.</summary>
    private string? Called(IrExpr expression) => expression switch {
      IrCall call => call.Function,
      IrMethodCall { Kind: IrMethodCallKind.Direct } call when call.Method.IsStatic || call.Target is IrLocalRef target && target.Local == this._receiver => call.Method.Function,
      _ => null
    };

    /// <summary>Whether a method calls one its class overrides, which only a method of that class can do on the JVM.</summary>
    private static bool CallsBase(IrFunction function) => IrTree.Nodes(function.Body).Any(node => node is IrMethodCall { Kind: IrMethodCallKind.Base });

    /// <summary>The module with the copies, each behind its function, and the calls that go to them.</summary>
    public IrModule AddTo(IrModule module) => module with { Functions = [.. module.Functions.SelectMany(this.WithCopy)] };

    private IEnumerable<IrFunction> WithCopy(IrFunction function) {
      // Nobody knows what others give the function itself, so the calls it makes to itself do not go to its copy.
      this._original = function.Name;
      this._receiver = this.ReceiverOf(function);
      yield return function with { Body = this.Block(function.Body) };
      this._original = null;
      if (this._names.TryGetValue(function.Name, out var name))
        yield return function with { Name = name, IsPublic = false, Defaults = [], OverloadOf = null, Body = this.Block(function.Body) };
    }

    protected override IrExpr Value(IrExpr expression) {
      var inside = this.Inside(expression);
      if (this.Called(inside) is not { } function || function == this._original || this.IsGivenOn(inside) || !this._names.TryGetValue(function, out var name))
        return inside;
      return new IrCall(name, inside.Type, IrTree.Operands(inside)) { Origins = inside.Origins };
    }

    /// <summary>
    /// The rebuilt module without the copies that save no arbitrary-precision integer: no call gives them a word it has
    /// computed, and they make as many as the function they are of. Their calls go back to the functions.
    /// </summary>
    public IrModule Kept(IrModule module) {
      // A copy that goes takes its own calls with it, which may be the ones another one stayed for.
      while (this.Useless(module) is { Count: > 0 } useless) {
        module = new Returned(useless, this._methods).Run(module);
        foreach (var function in useless.Values)
          this._names.Remove(function.Name);
      }

      return module;
    }

    /// <summary>The functions by those copies of them that save nothing. One that takes a number as two words saves that number (#3645).</summary>
    private Dictionary<string, IrFunction> Useless(IrModule module) {
      var functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
      var fields = new JvmWordFields(module);
      var given = module.Functions.SelectMany(function => IrTree.Nodes(function.Body).OfType<IrCall>().Where(call => call.Function != function.Name && call.Arguments.Any(argument => IsComputedWord(argument, fields)))).Select(call => call.Function).ToHashSet(StringComparer.Ordinal);
      return this._names.Where(pair => !given.Contains(pair.Value) && functions[pair.Value].Parameters.Count == functions[pair.Key].Parameters.Count && !TakesArray(functions[pair.Value], functions[pair.Key]) && this.Made(functions[pair.Value], fields) >= this.Made(functions[pair.Key], fields)).ToDictionary(pair => pair.Value, pair => functions[pair.Key], StringComparer.Ordinal);
    }

    private static bool HasBigInt(IrFunction function) => function.ReturnType.IsBigInt || function.Parameters.Any(parameter => parameter.Type.IsBigInt) || HasArray(function);

    private static bool HasArray(IrFunction function) => JvmWordArrays.IsArray(function.ReturnType) || function.Parameters.Any(parameter => JvmWordArrays.IsArray(parameter.Type));

    /// <summary>
    /// Whether a function that has a copy itself hands an array on. Only others still call it, with any numbers, so its
    /// arrays go to the functions the others know: in a copy they would take back the arrays of the module.
    /// </summary>
    private bool IsGivenOn(IrExpr call) => this._original is { } original && this._names.ContainsKey(original) && IrTree.Operands(call).Any(argument => JvmWordArrays.IsArray(argument.Type));

    /// <summary>Whether a copy takes or gives an array of words, which the function it is of does not know (#3420).</summary>
    private static bool TakesArray(IrFunction copy, IrFunction function)
      => copy.Parameters.Zip(function.Parameters, (taken, parameter) => (taken.Type, parameter.Type)).Append((copy.ReturnType, function.ReturnType)).Any(pair => JvmWordArrays.IsArray(pair.Item2) && !JvmWordArrays.IsArray(pair.Item1));

    /// <summary>Whether an argument is a word that was never an arbitrary-precision integer.</summary>
    private static bool IsComputedWord(IrExpr argument, JvmWordFields fields)
      => argument is IrBlockValue block ? IsComputedWord(block.Value, fields) : argument.Type == IrType.U64 && (argument is not (IrConst or IrConvert { Operand.Type.IsBigInt: true }) || argument is IrConvert { Operand: var operand } && fields.IsHeldLoad(operand));

    /// <summary>How many places of a function make an arbitrary-precision integer; not the ones a call of a copy is the reason for.</summary>
    private int Made(IrFunction function, JvmWordFields fields) => -fields.Unmade(function) + IrTree.Nodes(function.Body).Count(node => node is IrBinary { Type.IsBigInt: true } or IrUnary { Type.IsBigInt: true }
      || node is IrConvert { Type.IsBigInt: true, Operand: var operand } && !((operand is IrBlockValue block ? block.Value : operand) is IrCall call && this._names.ContainsValue(call.Function)));

  }

  /// <summary>Takes copies out of a module again.</summary>
  /// <param name="functions">The functions by the copies of them.</param>
  /// <param name="methods">The methods by their functions.</param>
  private sealed class Returned(Dictionary<string, IrFunction> functions, Dictionary<string, IrMethod> methods) : Mapper {

    /// <summary>The words taken from what a function gives in place of its copy: only of these is the whole number wanted, any other one is cut.</summary>
    private readonly HashSet<IrExpr> _taken = new(ReferenceEqualityComparer.Instance);

    public IrModule Run(IrModule module) => module with { Functions = [.. module.Functions.Where(function => !functions.ContainsKey(function.Name)).Select(function => function with { Body = this.Block(function.Body) })] };

    protected override IrExpr Value(IrExpr expression) => this.Inside(expression) switch {
      IrCall call when functions.TryGetValue(call.Function, out var function) => this.Back(call, function),
      // The word a call of a copy gave, made whole: what the function gives.
      IrConvert { Type.IsBigInt: true, Operand: IrConvert { Operand: var call } word } when this._taken.Contains(word) => call,
      var inside => inside
    };

    /// <summary>The call of the function in place of its copy, with the numbers the words were taken from.</summary>
    private IrExpr Back(IrCall call, IrFunction function) {
      IrExpr[] arguments = [.. call.Arguments.Zip(function.Parameters, (argument, parameter) => argument.Type == parameter.Type ? argument : Whole(argument))];
      IrExpr back = !methods.TryGetValue(function.Name, out var method) ? new IrCall(function.Name, function.ReturnType, arguments) { Origins = call.Origins }
        : method.IsStatic ? new IrMethodCall(function.ReturnType, method, null, arguments) { Origins = call.Origins }
        : new IrMethodCall(function.ReturnType, method, arguments[0], arguments[1..]) { Origins = call.Origins };
      if (back.Type == call.Type)
        return back;

      var word = new IrConvert(call.Type, back);
      this._taken.Add(word);
      return word;
    }

    /// <summary>The number of an argument, which <see cref="Copies.Kept"/> knows to be a constant or a number cut to its word.</summary>
    private static IrExpr Whole(IrExpr argument) => argument switch {
      IrConst constant => new IrBigConst(unchecked((ulong)constant.Value)),
      IrBlockValue block => new IrBlockValue(block.Body, Whole(block.Value)) { Origins = block.Origins },
      _ => ((IrConvert)argument).Operand
    };

  }

}
