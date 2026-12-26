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
  /// every argument is known, so it can take and give words, while the function itself keeps its signature.
  /// </summary>
  private sealed class Copies : Mapper {

    /// <summary>The copies by the functions they are of.</summary>
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);

    /// <summary>The function whose body is rebuilt, where that is no copy.</summary>
    private string? _original;

    /// <summary>Chooses the functions.</summary>
    /// <param name="module">The module.</param>
    /// <param name="facts">What is known of its functions; nothing has to be found yet.</param>
    public Copies(IrModule module, JvmWordFacts facts) {
      var names = module.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
      var called = module.Functions.SelectMany(function => IrTree.Nodes(function.Body).OfType<IrCall>().Select(call => call.Function).Where(name => name != function.Name)).ToHashSet(StringComparer.Ordinal);
      foreach (var function in module.Functions) {
        if (!called.Contains(function.Name) || facts.IsOwn(function.Name) || facts.IsMember(function.Name) || !HasBigInt(function) || IrTree.Nodes(function.Body).Skip(HasArray(function) ? ArrayCopyLimit : CopyLimit).Any())
          continue;

        var name = function.Name + "$word";
        while (!names.Add(name))
          name += "$";
        this._names.Add(function.Name, name);
      }
    }

    /// <summary>Whether no function has a copy.</summary>
    public bool IsEmpty => this._names.Count == 0;

    /// <summary>The module with the copies, each behind its function, and the calls that go to them.</summary>
    public IrModule AddTo(IrModule module) => module with { Functions = [.. module.Functions.SelectMany(this.WithCopy)] };

    private IEnumerable<IrFunction> WithCopy(IrFunction function) {
      // Nobody knows what others give the function itself, so the calls it makes to itself do not go to its copy.
      this._original = function.Name;
      yield return function with { Body = this.Block(function.Body) };
      this._original = null;
      if (this._names.TryGetValue(function.Name, out var name))
        yield return function with { Name = name, IsPublic = false, Defaults = [], OverloadOf = null, Body = this.Block(function.Body) };
    }

    protected override IrExpr Value(IrExpr expression)
      => this.Inside(expression) is var inside && inside is IrCall call && call.Function != this._original && !this.IsGivenOn(call) && this._names.TryGetValue(call.Function, out var name) ? call with { Function = name } : inside;

    /// <summary>
    /// The rebuilt module without the copies that save no arbitrary-precision integer: no call gives them a word it has
    /// computed, and they make as many as the function they are of. Their calls go back to the functions.
    /// </summary>
    public IrModule Kept(IrModule module) {
      // A copy that goes takes its own calls with it, which may be the ones another one stayed for.
      while (this.Useless(module) is { Count: > 0 } useless) {
        module = new Returned(useless).Run(module);
        foreach (var function in useless.Values)
          this._names.Remove(function.Name);
      }

      return module;
    }

    /// <summary>The functions by those copies of them that save nothing.</summary>
    private Dictionary<string, IrFunction> Useless(IrModule module) {
      var functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
      var given = module.Functions.SelectMany(function => IrTree.Nodes(function.Body).OfType<IrCall>().Where(call => call.Function != function.Name && call.Arguments.Any(IsComputedWord))).Select(call => call.Function).ToHashSet(StringComparer.Ordinal);
      return this._names.Where(pair => !given.Contains(pair.Value) && !TakesArray(functions[pair.Value], functions[pair.Key]) && this.Made(functions[pair.Value]) >= this.Made(functions[pair.Key])).ToDictionary(pair => pair.Value, pair => functions[pair.Key], StringComparer.Ordinal);
    }

    private static bool HasBigInt(IrFunction function) => function.ReturnType.IsBigInt || function.Parameters.Any(parameter => parameter.Type.IsBigInt) || HasArray(function);

    private static bool HasArray(IrFunction function) => JvmWordArrays.IsArray(function.ReturnType) || function.Parameters.Any(parameter => JvmWordArrays.IsArray(parameter.Type));

    /// <summary>
    /// Whether a function that has a copy itself hands an array on. Only others still call it, with any numbers, so its
    /// arrays go to the functions the others know: in a copy they would take back the arrays of the module.
    /// </summary>
    private bool IsGivenOn(IrCall call) => this._original is { } original && this._names.ContainsKey(original) && call.Arguments.Any(argument => JvmWordArrays.IsArray(argument.Type));

    /// <summary>Whether a copy takes or gives an array of words, which the function it is of does not know (#3420).</summary>
    private static bool TakesArray(IrFunction copy, IrFunction function)
      => copy.Parameters.Zip(function.Parameters, (taken, parameter) => (taken.Type, parameter.Type)).Append((copy.ReturnType, function.ReturnType)).Any(pair => JvmWordArrays.IsArray(pair.Item2) && !JvmWordArrays.IsArray(pair.Item1));

    /// <summary>Whether an argument is a word that was never an arbitrary-precision integer.</summary>
    private static bool IsComputedWord(IrExpr argument) => argument.Type == IrType.U64 && argument is not (IrConst or IrConvert { Operand.Type.IsBigInt: true });

    /// <summary>How many places of a function make an arbitrary-precision integer; not the ones a call of a copy is the reason for.</summary>
    private int Made(IrFunction function) => IrTree.Nodes(function.Body).Count(node => node is IrBinary { Type.IsBigInt: true } or IrUnary { Type.IsBigInt: true }
      || node is IrConvert { Type.IsBigInt: true, Operand: var operand } && !(operand is IrCall call && this._names.ContainsValue(call.Function)));

  }

  /// <summary>Takes copies out of a module again.</summary>
  /// <param name="functions">The functions by the copies of them.</param>
  private sealed class Returned(Dictionary<string, IrFunction> functions) : Mapper {

    public IrModule Run(IrModule module) => module with { Functions = [.. module.Functions.Where(function => !functions.ContainsKey(function.Name)).Select(function => function with { Body = this.Block(function.Body) })] };

    protected override IrExpr Value(IrExpr expression) => this.Inside(expression) switch {
      IrCall call when functions.TryGetValue(call.Function, out var function) => Back(call, function),
      // The word a call of a copy gave, made whole: what the function gives.
      IrConvert { Type.IsBigInt: true, Operand: IrConvert { Operand: IrCall { Type.IsBigInt: true } call } } => call,
      var inside => inside
    };

    /// <summary>The call of the function in place of its copy, with the numbers the words were taken from.</summary>
    private static IrExpr Back(IrCall call, IrFunction function) {
      var back = call with { Function = function.Name, Type = function.ReturnType, Arguments = [.. call.Arguments.Zip(function.Parameters, (argument, parameter) => argument.Type == parameter.Type ? argument : Whole(argument))] };
      return back.Type == call.Type ? back : new IrConvert(call.Type, back);
    }

    /// <summary>The number of an argument, which <see cref="Copies.Kept"/> knows to be a constant or a number cut to its word.</summary>
    private static IrExpr Whole(IrExpr argument) => argument is IrConst constant ? new IrBigConst(unchecked((ulong)constant.Value)) : ((IrConvert)argument).Operand;

  }

}
