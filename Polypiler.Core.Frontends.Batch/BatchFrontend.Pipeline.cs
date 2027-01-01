using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Batch;

public static partial class BatchFrontend {

  private const int _maxFindstrLiteralLength = 511;

  private sealed partial class Parser {

    private static bool HasUnquotedPipe(string line) {
      var inQuotes = false;
      for (var index = 0; index < line.Length; ++index) {
        var ch = line[index];
        if (ch == '"') {
          inQuotes = !inQuotes;
          continue;
        }
        if (!inQuotes && ch == '|')
          return true;
      }
      return false;
    }

    private void EmitPipeline(SourceLine sourceLine, int[] args) {
      var line = sourceLine.Text;
      var number = sourceLine.Number;
      var (rawProducer, rawConsumer) = SplitPipeline(line, number);
      var lineExpr = this.ParseEchoProducer(rawProducer, number, args, out var growth);
      var pattern = ParseFindstrConsumer(rawConsumer, number);
      CheckCommandLength(sourceLine.PhysicalLength + growth, number, "expanded pipeline command");

      var lineLocal = this.StringTemp();
      var lineRef = new IrLocalRef(lineLocal);
      var matchLabel = this.SyntheticLabel();
      var afterLabel = this.SyntheticLabel();
      var matches = new IrIntrinsic(IrIntrinsicOp.StrContains, IrType.Bool, [lineRef, new IrStrConst(pattern)]);

      this.Emit(new Assignment(number, lineLocal, lineExpr));
      this.Emit(new Jump(number, matchLabel, matches));
      this.Emit(new Assignment(number, this._errorLevel, new IrConst(IrType.I32, 1)));
      this.Emit(new Jump(number, afterLabel, null));
      this.Mark(matchLabel);
      this.Emit(new WriteLine(number, lineRef));
      this.Emit(new Assignment(number, this._errorLevel, new IrConst(IrType.I32, 0)));
      this.Mark(afterLabel);
    }

    private static (string Producer, string Consumer) SplitPipeline(string line, int number) {
      var inQuotes = false;
      var pipeIndex = -1;
      for (var index = 0; index < line.Length; ++index) {
        var ch = line[index];
        if (ch == '"') {
          inQuotes = !inQuotes;
          continue;
        }
        if (inQuotes || ch != '|')
          continue;
        if (index + 1 < line.Length && line[index + 1] == '|')
          throw new Refusal(number, "unsupported '||' command operator");
        if (pipeIndex >= 0)
          throw new Refusal(number, "multi-stage pipelines are not supported");
        pipeIndex = index;
      }

      if (inQuotes)
        throw new Refusal(number, "unterminated quote in pipeline", malformed: true);

      var rawProducer = line[..pipeIndex];
      var rawConsumer = line[(pipeIndex + 1)..];
      if (string.IsNullOrWhiteSpace(rawProducer) || string.IsNullOrWhiteSpace(rawConsumer))
        throw new Refusal(number, "empty pipeline stage", malformed: true);

      return (rawProducer, rawConsumer);
    }

    private IrExpr ParseEchoProducer(string rawProducer, int number, int[] args, out int growth) {
      // Preserve trailing spaces before '|' because cmd.exe passes them as part of ECHO's output line.
      var producer = rawProducer.TrimStart(' ', '\t');
      if (producer.StartsWith('('))
        throw new Refusal(number, "grouped block pipeline producers are not supported");
      if (producer.Length < 5
          || !producer.AsSpan(0, 4).Equals("echo", StringComparison.OrdinalIgnoreCase)
          || producer[4] is not (' ' or '\t' or '('))
        throw new Refusal(number, $"unsupported pipeline producer '{producer.Trim()}'");

      var payload = producer[5..];
      var inQuotes = false;
      var literal = new StringBuilder(payload.Length);
      var parts = new List<IrExpr>();
      growth = 0;

      for (var index = 0; index < payload.Length; ++index) {
        var ch = payload[index];
        if (ch == '"') {
          inQuotes = !inQuotes;
          literal.Append(ch);
          continue;
        }
        if (!inQuotes && ch is '<' or '>' or '&' or '^')
          throw new Refusal(number, $"unsupported shell operator '{ch}' in ECHO pipeline stage");
        if (ch == '!')
          throw new Refusal(number, "delayed expansion in pipeline stage is not supported");
        if (ch == '%') {
          if (index + 1 < payload.Length && payload[index + 1] is >= '1' and <= '9') {
            var slot = payload[index + 1] - '1';
            if (slot >= args.Length)
              throw new Refusal(number, $"unbound positional parameter %{payload[index + 1]}");
            literal.Append(args[slot].ToString(CultureInfo.InvariantCulture));
            growth += _maxInt32TextLength - 2;
            ++index;
            continue;
          }
          var close = payload.IndexOf('%', index + 1);
          if (close > index + 1 && IsBatchIdentifier(payload.AsSpan(index + 1, close - index - 1))) {
            var name = payload[(index + 1)..close];
            if (literal.Length > 0) {
              parts.Add(new IrStrConst(literal.ToString()));
              literal.Clear();
            }
            var local = this.EnvironmentValue(name);
            parts.Add(new IrIntrinsic(IrIntrinsicOp.FormatDotNet, IrType.String, [new IrLocalRef(local)]));
            growth += Math.Max(0, _maxInt32TextLength - (close - index + 1));
            index = close;
            continue;
          }
          throw new Refusal(number, "unsupported percent expansion in ECHO pipeline stage");
        }
        literal.Append(ch);
      }

      if (literal.Length > 0)
        parts.Add(new IrStrConst(literal.ToString()));

      return parts.Count switch {
        0 => new IrStrConst(""),
        1 => parts[0],
        _ => new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, parts)
      };
    }

    private static string ParseFindstrConsumer(string rawConsumer, int number) {
      var consumer = rawConsumer.Trim();
      var inQuotes = false;
      for (var index = 0; index < consumer.Length; ++index) {
        var ch = consumer[index];
        if (ch == '"') {
          inQuotes = !inQuotes;
          continue;
        }
        if (!inQuotes && ch is '<' or '>' or '&' or '^')
          throw new Refusal(number, $"unsupported shell operator '{ch}' in pipeline consumer");
      }

      var pos = 0;
      while (pos < consumer.Length && consumer[pos] is not (' ' or '\t'))
        ++pos;
      var executable = consumer[..pos];
      if (!executable.Equals("findstr", StringComparison.OrdinalIgnoreCase)
          && !executable.Equals("findstr.exe", StringComparison.OrdinalIgnoreCase))
        throw new Refusal(number, $"unknown pipeline stage '{executable}'");

      var sawLiteral = false;
      string? pattern = null;
      while (pos < consumer.Length) {
        while (consumer[pos] is ' ' or '\t')
          ++pos;

        if (pos + 2 <= consumer.Length
            && consumer.AsSpan(pos, 2).Equals("/l", StringComparison.OrdinalIgnoreCase)
            && (pos + 2 == consumer.Length || consumer[pos + 2] is ' ' or '\t')) {
          if (sawLiteral)
            throw new Refusal(number, "duplicate /L flag in FINDSTR stage");
          sawLiteral = true;
          pos += 2;
          continue;
        }

        if (pos + 3 <= consumer.Length
            && consumer.AsSpan(pos, 3).Equals("/c:", StringComparison.OrdinalIgnoreCase)) {
          if (pattern is not null)
            throw new Refusal(number, "duplicate /C flag in FINDSTR stage");
          pos += 3;
          if (pos >= consumer.Length || consumer[pos] != '"')
            throw new Refusal(number, "FINDSTR /C requires a double-quoted literal", malformed: true);
          var start = ++pos;
          while (consumer[pos] != '"') {
            if (consumer[pos] is '%' or '!')
              throw new Refusal(number, "dynamic expansion in FINDSTR /C literal is not supported");
            if (consumer[pos] == '\\' && consumer[pos + 1] == '"')
              throw new Refusal(number, "escaped quotes in FINDSTR /C literal are not supported");
            ++pos;
          }
          var value = consumer[start..pos];
          ++pos;
          if (pos < consumer.Length && consumer[pos] is not (' ' or '\t'))
            throw new Refusal(number, "malformed quoting in FINDSTR /C literal", malformed: true);
          if (value.Length == 0)
            throw new Refusal(number, "empty FINDSTR /C literal is not supported");
          if (value.Length > _maxFindstrLiteralLength)
            throw new Refusal(number, $"FINDSTR literal exceeds the {_maxFindstrLiteralLength}-byte limit");
          pattern = value;
          continue;
        }

        var tokenStart = pos;
        while (pos < consumer.Length && consumer[pos] is not (' ' or '\t'))
          ++pos;
        throw new Refusal(number, $"unsupported FINDSTR argument '{consumer[tokenStart..pos]}'");
      }

      if (!sawLiteral || pattern is null)
        throw new Refusal(number, "FINDSTR adapter requires /L and /C:\"...\"");

      return pattern;
    }

    private static bool IsBatchIdentifier(ReadOnlySpan<char> span) {
      if (!char.IsAsciiLetter(span[0]) && span[0] != '_')
        return false;
      for (var index = 1; index < span.Length; ++index)
        if (!char.IsAsciiLetterOrDigit(span[index]) && span[index] != '_')
          return false;
      return true;
    }

  }

}
