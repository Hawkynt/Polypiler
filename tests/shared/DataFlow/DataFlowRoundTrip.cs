using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.DataFlow;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Core.IR.Interpreter;
using Polypiler.Core.Optimize;
using Polypiler.Core.Recognize;
using Polypiler.Prototype.Testing;

namespace Polypiler.DataFlow.Testing;

/// <summary>
/// The tree-DIR round trip of the prototype fixtures (#2210), shared by the unit tier and the acceptance
/// steps: the round trip itself, the IR text it is compared by, the generated calls of functions of
/// scalars and what a run of one observed, and what a backend makes of a module.
/// </summary>
internal static class DataFlowRoundTrip {

  /// <summary>The exit code of an emission that ended in an exception rather than a diagnostic.</summary>
  public const int Crashed = -1;

  /// <summary>The steps a generated call of the original may take; one that needs more is not compared.</summary>
  public const long OriginalSteps = 1_000_000;

  /// <summary>The most generated calls per function: every combination of boundary values up to this many, else a seeded sample.</summary>
  public const int CallsPerFunction = 64;

  private static readonly string _root = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "prototype");

  /// <summary>The C# files of the prototype fixtures, relative to their folder, in ordinal order.</summary>
  public static IEnumerable<string> Files()
    => Directory.GetFiles(_root, "*.cs", SearchOption.AllDirectories)
      .Select(path => Path.GetRelativePath(_root, path).Replace(Path.DirectorySeparatorChar, '/'))
      .Order(StringComparer.Ordinal);

  /// <summary>A fixture imported alone, or <see langword="null"/> where the frontend needs its neighbours or refuses it.</summary>
  public static IrModule? Imported(string file)
    => CSharpFrontend.Import(Path.GetFileName(file), File.ReadAllText(Path.Combine(_root, file.Replace('/', Path.DirectorySeparatorChar)))).Module;

  /// <summary>
  /// The round trip of a module: each function that converts into DIR is structured back and keeps
  /// everything but its parameters, locals and body; every other function is the very same object.
  /// </summary>
  public static IrModule Of(IrModule module, ICollection<Diagnostic> diagnostics) {
    var dir = TreeToDir.Convert(module, diagnostics);
    return module with {
      Functions = [.. module.Functions.Select(function => dir.Find(function.Name) is { } converted
        ? DirToTree.Structure(converted, diagnostics, module.Constants) is var structured
          ? function with { Parameters = structured.Parameters, Locals = structured.Locals, Body = structured.Body }
          : function
        : function)]
    };
  }

  /// <summary>The mismatches of the generated calls of a module's functions of scalars, the number compared and the number over the original's budget.</summary>
  public static (List<string> Mismatches, int Compared, int Skipped) Compare(IrModule original, IrModule round) {
    var (mismatches, compared, skipped) = (new List<string>(), 0, 0);
    var sized = Sized(original);
    foreach (var function in original.Functions.Where(function => Runnable(function) && !sized.Contains(function.Name)))
      foreach (var arguments in Arguments(function)) {
        var before = IrInterpreter.Run(original, function.Name, arguments, new InterpreterOptions(MaxSteps: OriginalSteps));
        if (before.Outcome == Outcome.Aborted && before.Diagnostic?.Code == "PLY0121") {
          ++skipped;
          continue;
        }

        ++compared;
        var after = IrInterpreter.Run(round, function.Name, arguments, new InterpreterOptions(MaxSteps: before.Steps * 8 + 10_000));
        if (Shown(before) != Shown(after))
          mismatches.Add($"{function.Name}({string.Join(", ", arguments)}): original {Shown(before)}, round trip {Shown(after)}");
      }

    return (mismatches, compared, skipped);
  }

  /// <summary>
  /// The functions that make, or call one that makes, an array whose length is not a constant: called at the
  /// boundary values, one is as long as the largest of them, which the interpreter fills element by element
  /// outside its step budget. The call lists of the fixtures still run them.
  /// </summary>
  private static HashSet<string> Sized(IrModule module) {
    static bool Allocates(IrFunction function) => IrTree.Nodes(function.Body).Any(node => node is IrNewArray { Length: not IrConst }
      || node is IrIntrinsic { Op: IrIntrinsicOp.StackAlloc, Arguments: [not IrConst, ..] });
    var callers = module.Functions.SelectMany(function => IrTree.Nodes(function.Body).OfType<IrCall>().Select(call => (Caller: function.Name, call.Function)))
      .ToLookup(edge => edge.Function, edge => edge.Caller);
    var sized = module.Functions.Where(Allocates).Select(function => function.Name).ToHashSet(StringComparer.Ordinal);
    for (var pending = new Queue<string>(sized); pending.Count > 0;)
      foreach (var caller in callers[pending.Dequeue()])
        if (sized.Add(caller))
          pending.Enqueue(caller);

    return sized;
  }

  /// <summary>A function the generated calls run: public, of scalar parameters and a scalar or no result.</summary>
  private static bool Runnable(IrFunction function)
    => function.IsPublic && function.Parameters.All(parameter => IrValue.IsScalar(parameter.Type) && !parameter.Type.IsBigInt)
      && (function.ReturnType.Representation == IrType.Void || IrValue.IsScalar(function.ReturnType));

  /// <summary>Every combination of the boundary values of the parameters, or a seeded sample of them where there are more.</summary>
  public static IEnumerable<ImmutableArray<IrValue>> Arguments(IrFunction function) {
    var edges = function.Parameters.Select(parameter => Edges(parameter.Type)).ToList();
    var total = edges.Aggregate(1L, (product, values) => Math.Min(product * values.Count, long.MaxValue / 64));
    if (total <= CallsPerFunction) {
      IEnumerable<ImmutableArray<IrValue>> combinations = [[]];
      foreach (var values in edges)
        combinations = combinations.SelectMany(_ => values, (prefix, value) => prefix.Add(value)).ToList();
      return combinations;
    }

    var random = new Random(PrototypeCases.Seed);
    return [.. Enumerable.Range(0, CallsPerFunction).Select(_ => edges.Select(values => values[random.Next(values.Count)]).ToImmutableArray())];
  }

  /// <summary>The boundary values of a scalar type: those of the C# type of its width, as the prototype cases have them.</summary>
  public static IReadOnlyList<IrValue> Edges(IrType type) {
    var representation = type.Representation;
    if (representation == IrType.Bool)
      return [new IrValue(type, 0), new IrValue(type, 1)];
    if (representation == IrType.F32)
      return [.. PrototypeCases.Edges(typeof(float)).Select(value => IrValue.Of((float)value))];
    if (representation == IrType.F64)
      return [.. PrototypeCases.Edges(typeof(double)).Select(value => IrValue.Of((double)value))];

    var clr = representation.Kind switch {
      IrTypeKind.I8 => typeof(sbyte),
      IrTypeKind.U8 => typeof(byte),
      IrTypeKind.I16 => typeof(short),
      IrTypeKind.U16 => typeof(ushort),
      IrTypeKind.I32 => typeof(int),
      IrTypeKind.U32 => typeof(uint),
      IrTypeKind.I64 => typeof(long),
      _ => typeof(ulong)
    };
    var mask = (BigInteger.One << representation.Bits) - 1;
    return [.. PrototypeCases.Edges(clr).Select(value => new IrValue(type, BigInteger.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture) & mask))];
  }

  /// <summary>What a run observed, as compared: the outcome, the value or trap, the class thrown, the reason of an abort and every effect.</summary>
  public static string Shown(ExecutionResult result)
    => $"{result.Outcome} {result.Value} {result.Trap} {result.Thrown} {result.Diagnostic?.Code} [{string.Join("; ", result.Trace)}]";

  /// <summary>The exit code and the error text of translating an optimized module to a backend in a profile.</summary>
  public static (int Code, string Error) Emitted(IrModule optimized, string backend, string profile, string directory) {
    var options = new Dictionary<string, string> { ["--to"] = backend, ["--profile"] = profile, ["--output"] = directory };
    var (output, error) = (new StringWriter(), new StringWriter());
    int code;
    try {
      code = TranslateCommand.Emit(optimized, options, output, error);
    } catch (Exception exception) when (exception is not OutOfMemoryException) {
      // A backend that fails on a module refuses it: as written, the round trip is not held to it.
      code = Crashed;
      error.Write(exception.ToString());
    }

    if (Directory.Exists(directory))
      Directory.Delete(directory, true);
    return (code, error.ToString());
  }

  /// <summary>A module optimized as translate does it for no target in particular.</summary>
  public static IrModule Optimized(IrModule module) => Optimizer.Run(module, new OptimizerOptions { Target = RuleTarget.Neutral }).Module;

  private static readonly ConcurrentDictionary<string, Lazy<(IrModule Original, IrModule Round)?>> _prepared = new(StringComparer.Ordinal);

  /// <summary>A fixture as written and round-tripped, each optimized, made once for every backend and profile; <see langword="null"/> where the frontend does not import it alone.</summary>
  public static (IrModule Original, IrModule Round)? Prepared(string file)
    => _prepared.GetOrAdd(file, key => new Lazy<(IrModule, IrModule)?>(() => Imported(key) is { } module ? (Optimized(module), Optimized(Of(module, []))) : null)).Value;

  /// <summary>The fixtures a backend refuses round-tripped though it takes them as written, in a profile: their exit codes, and how many it accepts and refuses as written.</summary>
  public static (List<string> Differing, int Accepted, int Refused) Accepts(string backend, string profile, IEnumerable<string> files) {
    var directory = Path.Combine(Path.GetTempPath(), "polypiler-roundtrip-" + Guid.NewGuid().ToString("N"));
    var differing = new List<string>();
    var (accepted, refused) = (0, 0);
    try {
      foreach (var file in files) {
        if (Prepared(file) is not var (original, round))
          continue;

        if (Emitted(original, backend, profile, Path.Combine(directory, "original")).Code != 0) {
          ++refused;
          continue;
        }

        // A backend may take a round-tripped fixture it refuses as written - the conversions fold and drop
        // what it refuses - but never refuse one it takes.
        ++accepted;
        if (Emitted(round, backend, profile, Path.Combine(directory, "round")) is { Code: not 0 } failed)
          differing.Add($"{file}: refused round-tripped, {failed.Code}: {failed.Error}");
      }
    } finally {
      if (Directory.Exists(directory))
        Directory.Delete(directory, true);
    }

    return (differing, accepted, refused);
  }

  /// <summary>The IR text of a module: every function, every statement with the blocks it holds, every expression.</summary>
  public static string Text(IrModule module) {
    var text = new StringBuilder();
    foreach (var function in module.Functions) {
      text.Append($"fn {function.Name}({string.Join(", ", function.Parameters.Select(parameter => $"{parameter.Type} {parameter.Name}"))}) : {function.ReturnType}\n");
      Text(text, function.Body, 1);
    }

    return text.ToString();
  }

  private static void Text(StringBuilder text, IrBlock block, int depth) {
    var indent = new string(' ', 2 * depth);
    foreach (var statement in block.Statements) {
      switch (statement) {
        case IrBlock inner:
          text.Append(indent).Append("{\n");
          Text(text, inner, depth + 1);
          text.Append(indent).Append("}\n");
          break;
        case IrIf choice:
          text.Append(indent).Append($"if {Of(choice.Condition)}\n");
          Text(text, choice.Then, depth + 1);
          if (choice.Else is { } otherwise) {
            text.Append(indent).Append("else\n");
            Text(text, otherwise, depth + 1);
          }

          break;
        case IrWhile loop:
          text.Append(indent).Append($"while {Of(loop.Condition)}\n");
          Text(text, loop.Body, depth + 1);
          break;
        case IrDoWhile loop:
          text.Append(indent).Append("do\n");
          Text(text, loop.Body, depth + 1);
          text.Append(indent).Append($"while {Of(loop.Condition)}\n");
          break;
        case IrFor loop:
          text.Append(indent).Append($"for {Of(loop.Condition)}\n");
          Text(text, loop.Body, depth + 1);
          text.Append(indent).Append("step\n");
          Text(text, loop.Step, depth + 1);
          break;
        case IrSwitch choice:
          text.Append(indent).Append($"switch {Of(choice.Value)}\n");
          foreach (var section in choice.Sections) {
            text.Append(indent).Append($"case {string.Join(", ", section.Labels)}{(section.IsDefault ? " default" : "")}\n");
            Text(text, section.Body, depth + 1);
          }

          break;
        default:
          text.Append(indent).Append(statement switch {
            IrDeclare declare => $"var {declare.Local.Type} {declare.Local.Name}" + (declare.Initializer is null ? "" : " = " + Of(declare.Initializer)),
            IrAssign assign => $"{assign.Local.Name} = {Of(assign.Value)}",
            IrStore store => $"{Of(store.Array)}[{Of(store.Index)}] = {Of(store.Value)}",
            IrExprStmt expression => Of(expression.Expression),
            IrReturn returned => "return" + (returned.Value is null ? "" : " " + Of(returned.Value)),
            IrBreak => "break",
            IrContinue => "continue",
            _ => $"{statement.GetType().Name}({string.Join(", ", IrTree.Expressions(statement).Select(Of))})"
          }).Append('\n');
          break;
      }
    }
  }

  /// <summary>An expression in the IR text.</summary>
  public static string Of(IrExpr expression) => expression switch {
    IrConst constant => $"{constant.Value}:{constant.Type}",
    IrLocalRef reference => reference.Local.Name,
    IrConstRef reference => reference.Constant.Name,
    IrUnary unary => $"{unary.Op}({Of(unary.Operand)})",
    IrBinary binary => $"({Of(binary.Left)} {binary.Op} {Of(binary.Right)})",
    IrConvert conversion => $"{conversion.Contract}<{conversion.Type}>({Of(conversion.Operand)})",
    IrConditional choice => $"({Of(choice.Condition)} ? {Of(choice.WhenTrue)} : {Of(choice.WhenFalse)})",
    IrArrayLoad load => $"{Of(load.Array)}[{Of(load.Index)}]",
    IrArrayLength length => $"len({Of(length.Array)})",
    IrNewArray creation => $"new {creation.Type}({Of(creation.Length)})",
    IrCall call => $"call {call.Function}({string.Join(", ", call.Arguments.Select(Of))})",
    IrIntrinsic intrinsic => $"{intrinsic.Op}<{intrinsic.Type}>({string.Join(", ", intrinsic.Arguments.Select(Of))})",
    IrHost host => $"host {host.Op}<{host.Type}>({string.Join(", ", host.Arguments.Select(Of))})",
    IrStep step => $"step({Of(step.Target)}, {step.Increment}, {step.Postfix}, {step.Trap})",
    _ => $"{expression.GetType().Name}<{expression.Type}>"
  };

  /// <summary>The messages of the functions left as a tree.</summary>
  public static string Described(IEnumerable<Diagnostic> diagnostics) {
    var left = diagnostics.Where(diagnostic => diagnostic.Code == "PLY4107").Select(diagnostic => diagnostic.Message).ToList();
    return left.Count == 0 ? "every function round-tripped" : $"{left.Count} left as a tree: {string.Join("; ", left)}";
  }

}
