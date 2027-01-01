using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Polypiler.Tooling.Cipher;

namespace Polypiler.Tooling.Corpus;

public static partial class CSharpCorpusDriver {

  /// <summary>JavaScript, the default profile: a target of this harness alone (#4572), the files of Cipher are JavaScript already.</summary>
  public static KatTarget JavaScriptTarget { get; } = new("javascript", "javascript", null);

  private static IReadOnlyList<string> WriteJavaScript(string folder, CSharpCorpusSource source) {
    WriteText(folder, "driver.mjs", JavaScript(source));
    return ["node", Path.Combine(folder, "driver.mjs"), Path.Combine(folder, Cases), Path.Combine(folder, Results)];
  }

  /// <summary>
  /// The JavaScript program (#4572). A span is a <c>Uint8Array</c>, an integer of 64 bits a <c>BigInt</c>.
  /// An error the engine throws because the program is wrong is no rejection.
  /// </summary>
  /// <param name="source">The class and its methods.</param>
  public static string JavaScript(CSharpCorpusSource source) {
    ArgumentNullException.ThrowIfNull(source);
    var calls = Calls(source, method => method, JavaScriptArgument, (returns, call) => returns == CSharpCorpusSource.Bytes ? $"hexadecimal({call})" : $"String({call})", "translation.");
    return $$"""
      import { readFileSync, writeFileSync } from "node:fs";
      import * as translation from "./{{Sources}}/{{source.Type}}.mjs";

      const bytes = text => text === "-" ? new Uint8Array(0) : Uint8Array.from(Buffer.from(text, "hex"));

      const hexadecimal = data => Buffer.from(data).toString("hex") || "-";

      const calls = {
      {{string.Join('\n', calls.Select(call => $"  \"{call.Name}\": part => {call.Text},"))}}
      };

      const call = line => {
        const part = line.split(" ");
        try {
          return calls[part[0]](part);
        } catch (error) {
          const wrong = error instanceof TypeError || error instanceof ReferenceError || (error instanceof RangeError && /call stack/.test(error.message));
          return `${wrong ? "?" : "!"} ${error?.name}: ${error?.message}`.replace(/\s+/g, " ");
        }
      };

      const cases = readFileSync(process.argv[2], "utf8").split("\n").filter(line => line !== "");
      writeFileSync(process.argv[3], cases.map(line => call(line) + "\n").join(""));

      """.ReplaceLineEndings("\n");
  }

  private static string JavaScriptArgument(string parameter, string argument)
    => parameter == CSharpCorpusSource.Span ? $"bytes({argument})" : CSharpCorpusSource.Integers[parameter].Bits == 64 ? $"BigInt({argument})" : $"Number({argument})";

  /// <summary>The first error node writes: the line of the error itself, not that of the place in the file it quotes.</summary>
  private static string FirstJavaScriptError(string text)
    => text.Split('\n').Select(line => line.Trim()).FirstOrDefault(line => JavaScriptError().IsMatch(line)) ?? KatHarness.FirstProblem(text, ": error ");

  [GeneratedRegex(@"^\w*Error(?: \[\w+\])?: ")]
  private static partial Regex JavaScriptError();

}
