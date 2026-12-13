using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.Frontends.Batch.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Batch;

public static partial class BatchFrontend {

  private const int _commandLimit = 8191;
  private const int _maxInt32TextLength = 11;
  private const int _maxExpandedInstructions = 100_000;

  private sealed partial class Parser(string source) {

    private readonly Dictionary<string, IrLocal> _envLocals = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IrLocal> _allLocals = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _sourceLabels = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<SourceLine> _lines = [];
    private readonly Dictionary<string, int> _emittedLabels = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Instruction> _instructions = [];
    private readonly IrLocal _errorLevel = new("batchErrorLevel", IrType.I32);
    private int _nextTemp;
    private int _nextSyntheticLabel;
    private int _nextFrameId;

    private sealed record SourceLine(int Number, string Text, int PhysicalLength, CompoundFor? Compound = null);
    private sealed record CompoundFor(ForHeaderResult Header, IReadOnlyList<(int Line, string Text)> Body);
    private sealed record NumericBody(int Line, string Destination, string Expression);
    private sealed record ChainStage(string Separator, string Command);

    public Script Read() {
      var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
      var sawEcho = false;
      var localized = false;
      var delayed = false;
      for (var index = 0; index < lines.Length; ++index) {
        var lineNumber = index + 1;
        var raw = lines[index];
        CheckPhysicalLine(raw, lineNumber);
        var line = raw.Trim();
        if (line.Length == 0)
          continue;
        if (!localized) {
          if (!sawEcho && line.Equals("@echo off", StringComparison.OrdinalIgnoreCase)) {
            sawEcho = true;
            continue;
          }
          var preamble = BatchGrammarParser.TryPreamble(line);
          if (preamble is null)
            throw new Refusal(lineNumber, "missing SETLOCAL EnableExtensions prologue with a delayed expansion mode", malformed: true);
          localized = true;
          delayed = preamble.DelayedExpansion;
          continue;
        }
        var compound = BatchGrammarParser.TryForHeader(line);
        if (compound is not null) {
          this._lines.Add(ReadCompound(compound, lines, ref index));
          continue;
        }
        if (line == "(") {
          this._lines.Add(ReadParenBlock(lines, ref index));
          continue;
        }
        var label = BatchGrammarParser.TryLabel(line);
        if (label is not null) {
          if (!this._sourceLabels.TryAdd(label, this._lines.Count))
            throw new Refusal(lineNumber, $"duplicate label {label}", malformed: true);
        } else {
          this._lines.Add(new(lineNumber, line, raw.Length));
        }
      }

      if (!localized || this._lines.Count == 0)
        throw new Refusal(lines.Length, "the script has no instructions", malformed: true);

      this._allLocals.Add("$errorlevel", this._errorLevel);
      this.ExpandFrame(0, [], isSubroutine: false, returnLabel: null, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

      var preassigned = new HashSet<IrLocal> { this._errorLevel };
      var scoped = this._envLocals.Values.ToHashSet();
      return new(this._instructions, this._emittedLabels, this._allLocals, preassigned: preassigned, scopedLocals: scoped, initialDelayedExpansion: delayed);
    }

    private static SourceLine ReadCompound(ForHeaderResult header, string[] lines, ref int index) {
      var first = index + 1;
      var width = lines[index].Length;
      var tail = header.Tail;
      var commands = new List<(int Line, string Text)>();
      while (true) {
        var number = index + 1;
        var command = tail.TrimEnd();
        var closes = command.EndsWith(')');
        if (closes)
          command = command[..^1];
        if (!string.IsNullOrWhiteSpace(command))
          commands.Add((number, command));

        if (closes) {
          if (commands.Count == 0)
            throw new Refusal(first, "empty compound FOR /L body", malformed: true);
          return new(first, lines[first - 1].Trim(), width, new(header, commands));
        }

        if (++index == lines.Length)
          throw new Refusal(first, "missing closing parenthesis for compound FOR /L", malformed: true);
        tail = lines[index];
        CheckPhysicalLine(tail, index + 1);
        width += 1 + tail.Length;
        CheckCommandLength(width, first, "compound FOR command");
      }
    }

    private static SourceLine ReadParenBlock(string[] lines, ref int index) {
      var first = index + 1;
      var width = lines[index].Length;
      var parts = new List<string>();
      while (++index < lines.Length) {
        var raw = lines[index];
        CheckPhysicalLine(raw, index + 1);
        width += 1 + raw.Length;
        CheckCommandLength(width, first, "parenthesized command block");
        var trimmed = raw.Trim();
        if (trimmed == ")") {
          if (parts.Count == 0)
            throw new Refusal(first, "empty parenthesized command block", malformed: true);
          return new(first, string.Join(" & ", parts), width);
        }
        if (trimmed.Length > 0)
          parts.Add(trimmed);
      }

      throw new Refusal(first, "missing closing parenthesis for command block", malformed: true);
    }

    private static IEnumerable<NumericBody> CompoundAssignments(CompoundFor compound) {
      foreach (var (line, text) in compound.Body)
        foreach (var stage in SplitChain(text, line)) {
          var assignment = BatchGrammarParser.TrySetArith(stage.Command);
          if (assignment is null || stage.Separator == "&&")
            throw new Refusal(line, "compound FOR /L requires SET /A assignments");
          yield return new(line, assignment.Destination, assignment.Expression);
        }
    }

    private static void CheckPhysicalLine(string raw, int number) {
      CheckCommandLength(raw.Length, number, "physical line");
      foreach (var character in raw)
        if (character is not '\t' && character is < ' ' or > '~')
          throw new Refusal(number, "only ASCII text with LF or CRLF is accepted", malformed: true);
    }

    private void ExpandFrame(int startSourceIndex, int[] args, bool isSubroutine, string? returnLabel, HashSet<string> activeCalls) {
      var frameId = this._nextFrameId++;
      // Emit every source line reachable in this frame so local GOTO/IF targets stay direct.
      var entryLabel = this.FrameTarget(frameId, startSourceIndex);
      var reachableSource = this.CollectFrameLines(startSourceIndex, args.Length);
      var ordered = reachableSource.Order().ToArray();

      // A label on the last line starts a subroutine without lines, which returns at once, as one that falls off the end.
      if (ordered.Length == 0) {
        var last = this._lines[^1].Number;
        this.Mark(entryLabel);
        this.Emit(new FrameUnwind(last, frameId));
        this.Emit(new Jump(last, returnLabel!, null));
        return;
      }

      // Ensure the frame starts at startSourceIndex when entered.
      if (ordered[0] != startSourceIndex)
        this.Emit(new Jump(this._lines[startSourceIndex].Number, entryLabel, null));

      for (var position = 0; position < ordered.Length; ++position) {
        var sourceIndex = ordered[position];
        var nextSourceIndex = position + 1 < ordered.Length ? ordered[position + 1] : -1;
        this.Mark(this.FrameTarget(frameId, sourceIndex));
        var terminated = this.EmitLine(this._lines[sourceIndex], frameId, args, isSubroutine, returnLabel, activeCalls);

        // If this line can fall through to sourceIndex + 1 and the next emitted line isn't sourceIndex + 1, bridge it.
        if (!terminated && sourceIndex + 1 < this._lines.Count && nextSourceIndex != sourceIndex + 1)
          this.Emit(new Jump(this._lines[sourceIndex].Number, this.FrameTarget(frameId, sourceIndex + 1), null));
        else if (!terminated && sourceIndex + 1 == this._lines.Count && isSubroutine) {
          this.Emit(new FrameUnwind(this._lines[sourceIndex].Number, frameId));
          this.Emit(new Jump(this._lines[sourceIndex].Number, returnLabel!, null));
        }
      }
    }

    private HashSet<int> CollectFrameLines(int startSourceIndex, int argCount) {
      var visited = new HashSet<int>();
      var queue = new Queue<int>();
      if (startSourceIndex < this._lines.Count && visited.Add(startSourceIndex))
        queue.Enqueue(startSourceIndex);

      while (queue.TryDequeue(out var index)) {
        var line = this._lines[index];
        if (line.Compound is not null || BatchGrammarParser.TryForNumeric(line.Text) is not null) {
          Enqueue(index + 1);
          continue;
        }
        var branch = BatchGrammarParser.TryIfGoto(line.Text);
        if (branch is not null) {
          var target = branch.Target;
          if (branch.Comparison == "EMPTY_ARG1") {
            if (argCount == 0) {
              if (!target.Equals(":eof", StringComparison.OrdinalIgnoreCase) && this._sourceLabels.TryGetValue(target, out var destination))
                Enqueue(destination);
            } else {
              Enqueue(index + 1);
            }
            continue;
          }
          if (!target.Equals(":eof", StringComparison.OrdinalIgnoreCase) && this._sourceLabels.TryGetValue(target, out var dest))
            Enqueue(dest);
          Enqueue(index + 1);
          continue;
        }
        if (BatchGrammarParser.TryIfAssign(line.Text) is not null
            || BatchGrammarParser.TryIfTrapExit(line.Text) is not null
            || HasUnquotedPipe(line.Text)) {
          Enqueue(index + 1);
          continue;
        }
        var stages = SplitChain(line.Text, line.Number);
        var unconditionalTerminal = false;
        foreach (var stage in stages) {
          var jump = BatchGrammarParser.TryGoto(stage.Command);
          if (jump is not null) {
            var target = jump.Target;
            if (!target.Equals(":eof", StringComparison.OrdinalIgnoreCase) && this._sourceLabels.TryGetValue(target, out var destination))
              Enqueue(destination);
            if (stage.Separator.Length == 0)
              unconditionalTerminal = true;
          } else if (BatchGrammarParser.TryExit(stage.Command) is not null && stage.Separator.Length == 0) {
            unconditionalTerminal = true;
          }
        }
        if (!unconditionalTerminal)
          Enqueue(index + 1);
      }

      return visited;

      void Enqueue(int target) {
        if (target < this._lines.Count && visited.Add(target))
          queue.Enqueue(target);
      }
    }

    private bool EmitLine(SourceLine sourceLine, int frameId, int[] args, bool isSubroutine, string? returnLabel, HashSet<string> activeCalls) {
      var line = sourceLine.Text;
      var number = sourceLine.Number;
      var physicalLength = sourceLine.PhysicalLength;

      if (line.StartsWith("for ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("for\t", StringComparison.OrdinalIgnoreCase)) {
        this.EmitForNumeric(sourceLine);
        return false;
      }

      var branch = BatchGrammarParser.TryIfGoto(line);
      if (branch is not null) {
        if (branch.Comparison == "EMPTY_ARG1") {
          if (args.Length != 0)
            return false;
          if (branch.Target.Equals(":eof", StringComparison.OrdinalIgnoreCase))
            this.EmitReturn(number, frameId, isSubroutine, returnLabel);
          else
            this.Emit(new Jump(number, this.ResolveLabel(branch.Target, frameId, number), null));
          return true;
        }

        CheckCommandLength(physicalLength + ExpansionGrowth(branch.Left) + ExpansionGrowth(branch.Right), number, "expanded IF command");
        var left = this.Operand(branch.Left, number, args);
        var right = this.Operand(branch.Right, number, args);
        var readsDelayed = IsDelayed(branch.Left) || IsDelayed(branch.Right);
        var condition = CompareExpr(branch.Comparison, left, right);
        var target = branch.Target;
        if (target.Equals(":eof", StringComparison.OrdinalIgnoreCase)) {
          var eofBranch = this.SyntheticLabel();
          var fallthrough = this.SyntheticLabel();
          this.Emit(new Jump(number, eofBranch, condition, readsDelayed));
          this.Emit(new Jump(number, fallthrough, null));
          this.Mark(eofBranch);
          this.EmitReturn(number, frameId, isSubroutine, returnLabel);
          this.Mark(fallthrough);
        } else {
          this.Emit(new Jump(number, this.ResolveLabel(target, frameId, number), condition, readsDelayed));
        }
        return false;
      }

      var ifAssign = BatchGrammarParser.TryIfAssign(line);
      if (ifAssign is not null) {
        CheckCommandLength(physicalLength + ExpansionGrowth(ifAssign.Left) + ExpansionGrowth(ifAssign.Right)
          + ExpansionGrowth(ifAssign.ThenValue) + ExpansionGrowth(ifAssign.ElseValue), number, "expanded IF command");
        var left = this.Operand(ifAssign.Left, number, args);
        var right = this.Operand(ifAssign.Right, number, args);
        var whenTrue = this.Operand(ifAssign.ThenValue, number, args);
        var whenFalse = this.Operand(ifAssign.ElseValue, number, args);
        var readsDelayed = IsDelayed(ifAssign.Left) || IsDelayed(ifAssign.Right)
          || IsDelayed(ifAssign.ThenValue) || IsDelayed(ifAssign.ElseValue);
        var condition = CompareExpr(ifAssign.Comparison, left, right);
        this.Emit(new Assignment(number, this.EnvLocal(ifAssign.Destination), new IrConditional(condition, whenTrue, whenFalse), readsDelayed));
        return false;
      }

      var ifTrap = BatchGrammarParser.TryIfTrapExit(line);
      if (ifTrap is not null) {
        CheckCommandLength(physicalLength + ExpansionGrowth(ifTrap.Left) + ExpansionGrowth(ifTrap.Right), number, "expanded IF command");
        var left = this.Operand(ifTrap.Left, number, args);
        var right = this.Operand(ifTrap.Right, number, args);
        var readsDelayed = IsDelayed(ifTrap.Left) || IsDelayed(ifTrap.Right);
        var condition = new IrBinary(IrBinaryOp.Equal, left, right);
        var trapBranch = this.SyntheticLabel();
        var fallthrough = this.SyntheticLabel();
        this.Emit(new Jump(number, trapBranch, condition, readsDelayed));
        this.Emit(new Jump(number, fallthrough, null));
        this.Mark(trapBranch);
        this.Emit(new Assignment(number, this._errorLevel, Constant(ifTrap.ExitCode, number)));
        this.EmitReturn(number, frameId, isSubroutine, returnLabel);
        this.Mark(fallthrough);
        return false;
      }

      if (HasUnquotedPipe(line)) {
        this.EmitPipeline(sourceLine, args);
        return false;
      }

      var stages = SplitChain(line, number);
      var parsedStages = stages.Select(stage => this.ParseStage(stage, number)).ToArray();

      // Phase 1: expand all percent operands across the entire physical line before any command runs.
      var growth = 0;
      var preExpanded = new Dictionary<(int Stage, int Slot), IrExpr>();
      var needsSnapshot = parsedStages.Length > 1;
      var expanded = new NumericExpansion(this);
      var arithmetic = new Dictionary<int, List<Assignment>>();
      for (var i = 0; i < parsedStages.Length; ++i) {
        if (parsedStages[i] is SetArithStage assignment)
          arithmetic.Add(i, expanded.ReadAll(new(number, assignment.Destination, assignment.Expression)));
        foreach (var (slot, token) in parsedStages[i].PercentOperands()) {
          growth += ExpansionGrowth(token);
          var expr = this.Operand(token, number, args);
          if (needsSnapshot && expr is IrLocalRef) {
            var temp = this.Temp();
            this.Emit(new Assignment(number, temp, expr));
            preExpanded.Add((i, slot), new IrLocalRef(temp));
          } else {
            preExpanded.Add((i, slot), expr);
          }
        }
        if (parsedStages[i] is SetValueStage sv && IsDelayed(sv.Operand))
          growth += ExpansionGrowth(sv.Operand);
        else if (parsedStages[i] is ExitStage ex && ex.Operand is { } exOp && IsDelayed(exOp))
          growth += ExpansionGrowth(exOp);
      }
      CheckCommandLength(physicalLength + growth + expanded.Growth, number, "expanded command");

      // Phase 2: execute stages left-to-right honoring & and &&.
      var lineEnd = parsedStages.Length > 1 ? this.SyntheticLabel() : null;
      var previousCanFail = false;
      var hasConditionalSkip = false;
      var terminated = false;
      for (var i = 0; i < parsedStages.Length; ++i) {
        var stage = parsedStages[i];
        if (stage.Separator == "&&" && previousCanFail) {
          hasConditionalSkip = true;
          this.Emit(new Jump(number, lineEnd!, new IrBinary(IrBinaryOp.NotEqual, new IrLocalRef(this._errorLevel), new IrConst(IrType.I32, 0))));
        }

        previousCanFail = false;
        terminated = false;
        switch (stage) {
          case SetArithStage:
            foreach (var item in arithmetic[i])
              this.Emit(item);
            break;
          case SetValueStage setValue:
            if (IsDelayed(setValue.Operand))
              this.Emit(new Assignment(number, this.EnvLocal(setValue.Destination), this.Operand(setValue.Operand, number, args), ReadsDelayedExpansion: true));
            else
              this.Emit(new Assignment(number, this.EnvLocal(setValue.Destination), preExpanded[(i, 0)]));
            break;
          case SetLocalStage local:
            this.Emit(new ScopePush(number, frameId, local.DelayedExpansion));
            this.Emit(new Assignment(number, this._errorLevel, new IrConst(IrType.I32, 0)));
            break;
          case EndLocalStage:
            this.Emit(new ScopePop(number, frameId));
            break;
          case GotoStage jump:
            if (jump.Target.Equals(":eof", StringComparison.OrdinalIgnoreCase))
              this.EmitReturn(number, frameId, isSubroutine, returnLabel);
            else
              this.Emit(new Jump(number, this.ResolveLabel(jump.Target, frameId, number), null));
            terminated = true;
            break;
          case ExitStage exit:
            if (exit.Operand is not null) {
              var exitExpr = IsDelayed(exit.Operand) ? this.Operand(exit.Operand, number, args) : preExpanded[(i, 0)];
              if (IsDelayed(exit.Operand) || exitExpr is not IrLocalRef { Local: var exitLocal } || exitLocal != this._errorLevel)
                this.Emit(new Assignment(number, this._errorLevel, exitExpr, ReadsDelayedExpansion: IsDelayed(exit.Operand)));
            }
            this.EmitReturn(number, frameId, isSubroutine, returnLabel);
            terminated = true;
            break;
          case CallStage call:
            if (!this._sourceLabels.TryGetValue(call.Target, out var calleeIndex))
              throw new Refusal(number, $"unknown label {call.Target}", malformed: true);
            if (!activeCalls.Add(call.Target))
              throw new Refusal(number, $"recursive CALL to :{call.Target}");
            var afterCall = this.SyntheticLabel();
            this.ExpandFrame(calleeIndex, call.Values, isSubroutine: true, returnLabel: afterCall, activeCalls);
            activeCalls.Remove(call.Target);
            this.Mark(afterCall);
            previousCanFail = true;
            break;
        }
      }

      if (lineEnd is not null)
        this.Mark(lineEnd);
      return terminated && !hasConditionalSkip;
    }

    private void EmitReturn(int line, int frameId, bool isSubroutine, string? returnLabel) {
      if (isSubroutine) {
        this.Emit(new FrameUnwind(line, frameId));
        this.Emit(new Jump(line, returnLabel!, null));
      } else {
        this.Emit(new Exit(line, new IrLocalRef(this._errorLevel)));
      }
    }

    private void EmitForNumeric(SourceLine line) {
      var number = line.Number;
      var match = (ForBounds?)line.Compound?.Header ?? BatchGrammarParser.TryForNumeric(line.Text);
      if (match is null)
        throw new Refusal(number, line.Text);

      var letter = match.Iterator;
      var startToken = match.Start.Trim();
      var stepToken = match.Step.Trim();
      var endToken = match.End.Trim();
      if (new[] { startToken, stepToken, endToken }.Any(token => token.Contains('%') || token.Contains('!')))
        throw new Refusal(number, "dynamic FOR /L bounds");

      var start = (int)Constant(startToken, number).Value;
      var step = (int)Constant(stepToken, number).Value;
      var end = (int)Constant(endToken, number).Value;
      if (step == 0)
        throw new Refusal(number, "FOR /L step cannot be zero");

      // Check post-body increment after the final executed iteration for Int32 overflow.
      if (step > 0 && start <= end) {
        var trips = ((long)end - start) / step + 1;
        var afterLast = start + trips * step;
        if (afterLast is > int.MaxValue or < int.MinValue)
          throw new Refusal(number, "FOR /L iterator increment exceeds Int32");
      } else if (step < 0 && start >= end) {
        var trips = ((long)start - end) / -(long)step + 1;
        var afterLast = start + trips * step;
        if (afterLast is > int.MaxValue or < int.MinValue)
          throw new Refusal(number, "FOR /L iterator increment exceeds Int32");
      }

      var iterator = this.Temp();
      var expansion = new NumericExpansion(this, (letter, iterator));
      var commands = line.Compound is { } compound ? CompoundAssignments(compound)
        : [new NumericBody(number, ((ForNumericResult)match).Destination, ((ForNumericResult)match).Expression)];
      var body = commands.Select(expansion.Read).ToArray();
      CheckCommandLength(line.PhysicalLength + expansion.Growth, number, "expanded FOR command");

      var header = this.SyntheticLabel();
      var after = this.SyntheticLabel();
      var zeroTrips = step > 0 ? start > end : start < end;
      if (!zeroTrips && start == int.MinValue && expansion.UsesIterator)
        throw new Refusal(number, "FOR /L expands an iterator outside the SET /A decimal magnitude limit");
      if (line.Compound is not null && zeroTrips) {
        // Percent snapshots already ran while constructing the command. Delayed operands do not run.
        this.Emit(new Jump(number, after, null));
        this.Mark(after);
        return;
      }

      var iteratorRef = new IrLocalRef(iterator);
      this.Emit(new Assignment(number, iterator, new IrConst(IrType.I32, start)));
      this.Mark(header);
      if (line.Compound is null) {
        var exitCondition = new IrBinary(step > 0 ? IrBinaryOp.Greater : IrBinaryOp.Less, iteratorRef, new IrConst(IrType.I32, end));
        this.Emit(new Jump(number, after, exitCondition));
      }
      foreach (var assignment in body)
        this.Emit(assignment);
      this.Emit(new Assignment(number, iterator, new IrBinary(IrBinaryOp.Add, iteratorRef, new IrConst(IrType.I32, step))));
      var repeat = line.Compound is null ? null
        : new IrBinary(step > 0 ? IrBinaryOp.LessOrEqual : IrBinaryOp.GreaterOrEqual, iteratorRef, new IrConst(IrType.I32, end));
      this.Emit(new Jump(number, header, repeat));
      this.Mark(after);
    }

    private sealed class NumericExpansion(Parser parser, (char Letter, IrLocal Local)? iterator = null) {
      private readonly Dictionary<IrLocal, IrLocal> _snapshots = [];

      public int Growth { get; private set; }
      public bool UsesIterator { get; private set; }

      public Assignment Read(NumericBody body) {
        if (iterator is { } binding) {
          var token = "%%" + binding.Letter;
          for (var index = 0; (index = body.Expression.IndexOf(token, index, StringComparison.Ordinal)) >= 0; index += token.Length) {
            this.Growth += _maxInt32TextLength - token.Length;
            this.UsesIterator = true;
          }
        }

        var readsDelayed = false;
        List<IrLocal>? decimalOperands = null;
        var value = new Arithmetic(body.Expression, body.Line, parser.EnvLocal, iterator, Expand).Read();
        return new(body.Line, parser.EnvLocal(body.Destination), value, readsDelayed, decimalOperands);

        IrLocal Expand(string token) {
          this.Growth += Math.Max(0, _maxInt32TextLength - token.Length);
          var local = parser.EnvironmentValue(token[1..^1]);
          if (token[0] == '!') {
            readsDelayed = true;
            (decimalOperands ??= []).Add(local);
            return local;
          }
          if (!this._snapshots.TryGetValue(local, out var snapshot)) {
            snapshot = parser.Temp();
            this._snapshots.Add(local, snapshot);
            parser.Emit(new Assignment(body.Line, snapshot, new IrLocalRef(local)));
          }
          (decimalOperands ??= []).Add(snapshot);
          return snapshot;
        }
      }

      public List<Assignment> ReadAll(NumericBody body) {
        var readsDelayed = false;
        List<IrLocal>? decimalOperands = null;
        var pairs = new Arithmetic(body.Expression, body.Line, parser.EnvLocal, iterator, Expand).ReadAssignments(body.Destination);
        var result = new List<Assignment>(pairs.Count);
        foreach (var (dest, value) in pairs)
          result.Add(new(body.Line, parser.EnvLocal(dest), value, readsDelayed, decimalOperands));
        return result;

        IrLocal Expand(string token) {
          this.Growth += Math.Max(0, _maxInt32TextLength - token.Length);
          var local = parser.EnvironmentValue(token[1..^1]);
          if (token[0] == '!') {
            readsDelayed = true;
            (decimalOperands ??= []).Add(local);
            return local;
          }
          if (!this._snapshots.TryGetValue(local, out var snapshot)) {
            snapshot = parser.Temp();
            this._snapshots.Add(local, snapshot);
            parser.Emit(new Assignment(body.Line, snapshot, new IrLocalRef(local)));
          }
          (decimalOperands ??= []).Add(snapshot);
          return snapshot;
        }
      }
    }

    private ParsedStage ParseStage(ChainStage stage, int number)
      => BatchGrammarParser.TryStage(stage.Command, number, stage.Separator)
        ?? throw new Refusal(number, stage.Command, malformed: stage.Command.StartsWith(':'));

    private static List<ChainStage> SplitChain(string line, int number) {
      var result = new List<ChainStage>();
      var inQuotes = false;
      var start = 0;
      var pendingSeparator = "";
      for (var index = 0; index < line.Length; ++index) {
        var ch = line[index];
        if (ch == '"') {
          inQuotes = !inQuotes;
          continue;
        }
        if (inQuotes || ch != '&')
          continue;

        var segment = line[start..index].Trim();
        if (segment.Length == 0)
          throw new Refusal(number, "empty command in chain", malformed: true);
        result.Add(new(pendingSeparator, segment));
        if (index + 1 < line.Length && line[index + 1] == '&') {
          pendingSeparator = "&&";
          ++index;
        } else {
          pendingSeparator = "&";
        }
        start = index + 1;
      }
      var tail = line[start..].Trim();
      if (tail.Length == 0)
        throw new Refusal(number, "trailing command separator", malformed: true);
      result.Add(new(pendingSeparator, tail));
      return result;
    }

    private string ResolveLabel(string target, int frameId, int number) {
      if (!this._sourceLabels.TryGetValue(target, out var sourceIndex))
        throw new Refusal(number, $"unknown label {target}", malformed: true);
      return this.FrameTarget(frameId, sourceIndex);
    }

    private string FrameTarget(int frameId, int sourceIndex)
      => $"$f{frameId.ToString(CultureInfo.InvariantCulture)}_{sourceIndex.ToString(CultureInfo.InvariantCulture)}";

    private string SyntheticLabel()
      => "$s" + this._nextSyntheticLabel++.ToString(CultureInfo.InvariantCulture);

    private void Mark(string label) => this._emittedLabels[label] = this._instructions.Count;

    private void Emit(Instruction instruction) {
      if (this._instructions.Count >= _maxExpandedInstructions)
        throw new Refusal(instruction.Line, "expanded Batch script exceeds instruction budget");
      this._instructions.Add(instruction);
    }

    private static bool IsDelayed(string token) => token.Length > 0 && token[0] == '!';

    private static IrBinary CompareExpr(string comparison, IrExpr left, IrExpr right) => new(comparison.ToUpperInvariant() switch {
      "EQU" => IrBinaryOp.Equal,
      "NEQ" => IrBinaryOp.NotEqual,
      "LSS" => IrBinaryOp.Less,
      "LEQ" => IrBinaryOp.LessOrEqual,
      "GTR" => IrBinaryOp.Greater,
      _ => IrBinaryOp.GreaterOrEqual
    }, left, right);

    private static int ExpansionGrowth(string token)
      => token.Length > 0 && token[0] is '%' or '!' ? Math.Max(0, _maxInt32TextLength - token.Length) : 0;

    private static void CheckCommandLength(int length, int line, string kind) {
      if (length > _commandLimit)
        throw new Refusal(line, $"{kind} exceeds the {_commandLimit}-character cmd limit");
    }

    private IrExpr Operand(string token, int line, int[] args) {
      if (token[0] == '!')
        return new IrLocalRef(this.EnvironmentValue(token[1..^1]));
      if (token[0] != '%')
        return Constant(token, line);
      if (token.Length == 2 && char.IsAsciiDigit(token[1])) {
        var slot = token[1] - '1';
        if (slot < 0 || slot >= args.Length)
          throw new Refusal(line, $"unbound positional parameter {token}");
        return new IrConst(IrType.I32, args[slot]);
      }
      return new IrLocalRef(this.EnvironmentValue(token[1..^1]));
    }

    private IrLocal EnvironmentValue(string name)
      => name.Equals("errorlevel", StringComparison.OrdinalIgnoreCase) ? this._errorLevel : this.EnvLocal(name);

    private IrLocal EnvLocal(string name) {
      if (name.Equals("errorlevel", StringComparison.OrdinalIgnoreCase))
        throw new Refusal(1, "assigning to ERRORLEVEL shadows the dynamic status");
      if (!this._envLocals.TryGetValue(name, out var local)) {
        local = new($"v{this._envLocals.Count.ToString(CultureInfo.InvariantCulture)}", IrType.I32);
        this._envLocals.Add(name, local);
        this._allLocals.Add(name, local);
      }
      return local;
    }

    private IrLocal Temp() {
      var temp = new IrLocal($"t{this._nextTemp++.ToString(CultureInfo.InvariantCulture)}", IrType.I32);
      this._allLocals.Add("$" + temp.Name, temp);
      return temp;
    }

    private IrLocal StringTemp() {
      var temp = new IrLocal($"s{this._nextTemp++.ToString(CultureInfo.InvariantCulture)}", IrType.String);
      this._allLocals.Add("$" + temp.Name, temp);
      return temp;
    }

  }

  internal static IrConst Constant(string text, int line) {
    if (!int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ||
        !text.Equals(value.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
      throw new Refusal(line, $"expected a canonical decimal Int32 literal, found {text}", malformed: true);
    return new(IrType.I32, value);
  }

}
