using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Batch;

public static partial class DosBatchEmitter {

  private sealed partial class Writer {

    // === Frames of the library helpers ===
    //
    // Every variable a script sets takes room in the environment, which COMMAND.COM keeps below 32 KB,
    // and a function's locals and temporaries are variables of their own. The helpers legalization
    // copied into the module call only one another and never back into the program, so two of them
    // are live at once only where one calls the other: each gets its frame above the frames of every
    // helper that calls it, and helpers that never call one another share the same variables. The words
    // of a frame are named W, counted from its base: the locals first, the temporaries above them.

    private readonly Dictionary<string, int> _frameBases = new(StringComparer.Ordinal);
    private int? _frame;
    private string? _frameReturn;

    /// <summary>The helpers that live in frames: copied from a library, not recursive, not an iterator.</summary>
    private HashSet<string> FramedHelpers() {
      var copied = this._module.Implementations.Select(pair => pair.Function).ToHashSet(StringComparer.Ordinal);
      return this._module.Functions
        .Where(function => copied.Contains(function.Name) && !this._recursiveFunctions.Contains(function.Name) && !IrSequences.IsIterator(function))
        .Select(function => function.Name)
        .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The helpers in an order in which every helper comes after each helper that calls it.</summary>
    private List<IrFunction> CallersFirst(HashSet<string> helpers) {
      var functions = this._module.Functions.Where(function => helpers.Contains(function.Name)).ToList();
      var callees = functions.ToDictionary(function => function.Name, Callees, StringComparer.Ordinal);
      var callers = functions.ToDictionary(function => function.Name, _ => 0, StringComparer.Ordinal);
      foreach (var callee in callees.Values.SelectMany(names => names))
        if (callers.ContainsKey(callee))
          ++callers[callee];

      var ready = new Queue<IrFunction>(functions.Where(function => callers[function.Name] == 0));
      var order = new List<IrFunction>();
      while (ready.Count > 0) {
        var next = ready.Dequeue();
        order.Add(next);
        foreach (var callee in callees[next.Name])
          if (callers.ContainsKey(callee) && --callers[callee] == 0)
            ready.Enqueue(functions.First(function => function.Name == callee));
      }

      if (order.Count != functions.Count)
        throw new InvalidOperationException("the library helpers call one another in a cycle");

      return order;

      HashSet<string> Callees(IrFunction function)
        => IrTree.Nodes(function.Body).OfType<IrCall>().Select(call => call.Function).Where(helpers.Contains).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Emits the helpers, each in the frame above those of its callers.</summary>
    private void EmitFramedHelpers(HashSet<string> helpers) {
      foreach (var helper in this.CallersFirst(helpers)) {
        var start = this._frameBases.GetValueOrDefault(helper.Name);
        this._frame = start;
        // The return address is the frame's too, so that helpers in the same frame share it.
        this._frameReturn = $"X{start:X3}";
        this.EmitUserFunction(helper);
        var end = Math.Max(this._frame!.Value, start + 1);
        this._frame = null;
        this._frameReturn = null;
        foreach (var callee in IrTree.Nodes(helper.Body).OfType<IrCall>().Select(call => call.Function).Where(helpers.Contains))
          this._frameBases[callee] = Math.Max(this._frameBases.GetValueOrDefault(callee), end);
      }
    }

    private HashSet<string>? _copied;

    /// <summary>Whether a function is one legalization copied from a library.</summary>
    private bool IsCopied(string function)
      => (this._copied ??= this._module.Implementations.Select(pair => pair.Function).ToHashSet(StringComparer.Ordinal)).Contains(function);

    /// <summary>The name of the trap of an exception class a library helper throws, or <see langword="null"/>.</summary>
    private static string? TrapName(IrClassType exception)
      => exception == IrExceptionClass.OverflowException ? "IntegerOverflow"
        : exception == IrExceptionClass.DivideByZeroException ? "DivideByZero"
        : null;

    /// <summary>Whether every local of a body is declared by a plain declaration, so that its block bounds its life.</summary>
    private static bool Scoped(IrBlock body)
      => !IrSequences.Statements(body).Any(statement => statement is IrUsing or IrTry or IrForEachCollection or IrForEachSequence)
        && !body.Statements.SelectMany(IrTree.Nodes).Any(node => node is IrLambda);

    /// <summary>
    /// Allocates the locals a block declares after those of the blocks around it: the locals of two
    /// blocks side by side, as the copies of an unrolled loop are, share the same words.
    /// </summary>
    private void AllocateScoped(IrBlock block, Action<IrLocal> register) {
      var high = this._frame!.Value;
      Walk(block);
      this._frame = high;

      void Walk(IrBlock inner) {
        var mark = this._frame!.Value;
        foreach (var statement in inner.Statements) {
          if (statement is IrDeclare declaration)
            register(declaration.Local);
          high = Math.Max(high, this._frame!.Value);
          foreach (var nested in IrTree.Blocks(statement))
            Walk(nested);
        }

        high = Math.Max(high, this._frame!.Value);
        this._frame = mark;
      }
    }

    /// <summary>The next local word of the frame being emitted.</summary>
    private string AllocateFrameWord() {
      var word = this._frame!.Value;
      this._frame = word + 1;
      var slot = Slot('W', word);
      this.ReserveSlotVars(slot);
      return slot;
    }

    /// <summary>The temporaries of a frame start at its base; the end of the frame grows with the highest one used.</summary>
    private int FrameTempBase => this._frame!.Value;

    private void EndFrameTemps(int end) => this._frame = Math.Max(this._frame!.Value, end);

  }

}
