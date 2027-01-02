using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using Polypiler.Tests.Acceptance.Infra;

namespace Polypiler.Tests.Acceptance.Go;

/// <summary>
/// The host operations of the Go backend (#3059) asked by a program the pinned go builds: what the process was
/// given and what it did is known to the test that starts it, the zone's changes to the tz database.
/// </summary>
[TestFixture, Category("EndToEnd"), Category("Layer.go"), RequiresToolchain("go")]
public sealed class GoHostTests {

  private const string Main = """
    package main

    import (
    	"fmt"
    	"os"
    	"strconv"
    	"time"
    	_ "time/tzdata"

    	gen "polytest/gen"
    )

    func text(s *string) string {
    	if s == nil {
    		return "null"
    	}
    	return strconv.Quote(*s)
    }

    func trap(f func()) (out string) {
    	defer func() { out = fmt.Sprint(recover()) }()
    	f()
    	return ""
    }

    func main() {
    	name, some := "PLY_HOST_SET", "some"
    	switch os.Args[1] {
    	case "write":
    		gen.Say(&some)
    		gen.Say(nil)
    		gen.Speak()
    	case "exit":
    		n, _ := strconv.Atoi(os.Args[2])
    		gen.Leave(int32(n))
    	case "process":
    		fmt.Println(len(*gen.Arguments()), (*gen.Arguments())[1], (*gen.Arguments())[2])
    		fmt.Println(text(gen.Variable("PLY_HOST_SET")), text(gen.Variable("PLY_HOST_EMPTY")), text(gen.Variable("PLY_HOST_NONE")))
    		fmt.Println(text(gen.VariableOf(&name)), text(gen.VariableOf(nil)))
    		fmt.Println(gen.Length("PLY_HOST_SET"), trap(func() { gen.Length("PLY_HOST_NONE") }))
    		fmt.Println(gen.Platform())
    		fmt.Println(gen.Program())
    	case "random":
    		first, inside, differ := gen.Draw(), true, false
    		for i := 0; i < 1000; i++ {
    			x := gen.Draw()
    			inside = inside && x >= 0 && x < 1
    			differ = differ || x != first
    		}
    		fmt.Println(inside, differ, first)
    		fmt.Println(len(gen.Secure(0)), len(gen.Secure(1)), len(gen.Secure(64)), string(gen.Secure(64)) != string(gen.Secure(64)))
    		fmt.Println(trap(func() { gen.Secure(-1) }))
    	case "clock":
    		before := time.Now().UnixNano()
    		wall := gen.Wall()
    		fmt.Println(before <= wall && wall <= time.Now().UnixNano())
    		start := gen.Monotonic()
    		gen.Sleep(-1 << 63)
    		gen.Sleep(-1)
    		gen.Sleep(0)
    		gen.Sleep(20000000)
    		fmt.Println(start >= 0, gen.Monotonic()-start >= 20000000)
    		time.Local, _ = time.LoadLocation("Europe/Berlin")
    		for _, t := range []int64{1711846800e9 - 1, 1711846800e9, 1729990800e9 - 1, 1729990800e9, -1000000000e9} {
    			fmt.Println(gen.Offset(t), gen.IsDst(t), gen.Abbreviation(t))
    		}
    	}
    }
    """;

  private static IrLocal L(string name, IrType type) => new(name, type);

  private static IrFunction Function(string name, IrType result, IrLocal[] parameters, params IrStmt[] body) => new(name, true, result, parameters, [], new IrBlock(body));

  private static IrFunction Asking(string name, IrHostOp op, params IrLocal[] parameters) {
    var operation = IrHost.Of(op, [.. parameters.Select(parameter => new IrLocalRef(parameter))]);
    return operation.Type == IrType.Void
      ? Function(name, IrType.Void, parameters, new IrExprStmt(operation), new IrReturn(null))
      : Function(name, operation.Type, parameters, new IrReturn(operation));
  }

  private static IrModule Module() {
    var (text, tested, named, code, time) = (L("text", IrType.String), L("name", IrType.String), L("name", IrType.String), L("code", IrType.I32), L("t", IrType.I64));
    IrExprStmt Write(IrHostOp op, IrExpr value) => new(IrHost.Of(op, value));
    return new("Hosted", [
      Function("speak", IrType.Void, [],
        Write(IrHostOp.WriteOutput, new IrStrConst("h\u00e9 \u20ac \ud83d\ude00 %d")), Write(IrHostOp.WriteError, new IrStrConst("warned\n")),
        Write(IrHostOp.WriteOutput, new IrStrConst("")), Write(IrHostOp.WriteOutput, new IrNull(IrType.String)), new IrReturn(null)),
      Function("say", IrType.Void, [text],
        new IrIf(new IrIsNull(new IrLocalRef(text)), new IrBlock([Write(IrHostOp.WriteError, new IrStrConst("none "))]), null),
        Write(IrHostOp.WriteOutput, new IrLocalRef(text)), new IrReturn(null)),
      Function("leave", IrType.Void, [code],
        new IrTry(new IrBlock([Write(IrHostOp.Exit, new IrLocalRef(code))]), [], new IrBlock([Write(IrHostOp.WriteOutput, new IrStrConst("late"))])), new IrReturn(null)),
      Asking("variable", IrHostOp.Environment, named),
      Function("variableOf", IrType.String, [tested],
        new IrIf(new IrIsNull(new IrLocalRef(tested)), new IrBlock([Write(IrHostOp.WriteError, new IrStrConst("none"))]), null),
        new IrReturn(IrHost.Of(IrHostOp.Environment, new IrLocalRef(tested)))),
      Function("length", IrType.I32, [named], new IrReturn(new IrIntrinsic(IrIntrinsicOp.StrLength, IrType.I32, [IrHost.Of(IrHostOp.Environment, new IrLocalRef(named))]))),
      Asking("arguments", IrHostOp.Arguments),
      Asking("platform", IrHostOp.Platform),
      Asking("program", IrHostOp.Program),
      Asking("draw", IrHostOp.Random),
      Asking("secure", IrHostOp.SecureRandomBytes, code),
      Asking("wall", IrHostOp.WallClock),
      Asking("monotonic", IrHostOp.MonotonicClock),
      Asking("offset", IrHostOp.LocalOffset, time),
      Asking("isDst", IrHostOp.LocalIsDst, time),
      Asking("abbreviation", IrHostOp.LocalAbbreviation, time),
      Asking("sleep", IrHostOp.Sleep, time)
    ]);
  }

  /// <summary>
  /// Standard streams of a byte per character (#3977): the characters C3 and 89 are the two bytes the harness reads as one
  /// character of UTF-8, nil writes nothing, and a character above 255 panics.
  /// </summary>
  [TestCase("go1.18")]
  [TestCase("go1.27")]
  public void ByteStreams_WriteAByteForACharacter(string profile) {
    var text = L("text", IrType.String);
    var module = new IrModule("Hosted", [Function("say", IrType.Void, [text],
      new IrIf(new IrIsNull(new IrLocalRef(text)), new IrBlock([new IrExprStmt(IrHost.Of(IrHostOp.WriteError, new IrStrConst("\u00C3\u0089")))]), null),
      new IrExprStmt(IrHost.Of(IrHostOp.WriteOutput, new IrLocalRef(text))), new IrReturn(null))]) { StandardStreams = IrTextEncoding.Latin1 };
    var translation = GoFixtures.Translate(module, GoProfile.Parse(profile));
    Assert.That(translation.Problems, Is.Empty);
    var runs = GoDriver.Programs(translation.Files!, """
      package main

      import (
      	"fmt"

      	gen "polytest/gen"
      )

      func main() {
      	defer func() { fmt.Print(recover()) }()
      	bytes, wide := "\u00C3\u0089", "A\u0100"
      	gen.Say(&bytes)
      	gen.Say(nil)
      	gen.Say(&wide)
      }
      """, new Dictionary<string, string>(), ["run"]);
    Assert.That(runs[0], Is.EqualTo((0, "\u00C9codec can't encode a character above 255", "\u00C9")));
  }

  [TestCase("go1.18")]
  [TestCase("go1.27")]
  public void Program_DoesWhatTheHostSays(string profile) {
    var translation = GoFixtures.Translate(Module(), GoProfile.Parse(profile));
    Assert.That(translation.Problems, Is.Empty);
    var environment = new Dictionary<string, string> { ["PLY_HOST_SET"] = "h\u00e9", ["PLY_HOST_EMPTY"] = "" };
    var runs = GoDriver.Programs(translation.Files!, Main, environment,
      ["write"], ["exit", "0"], ["exit", "3"], ["exit", "255"], ["process", "a b", "\u20ac"], ["random"], ["random"], ["clock"]);

    Assert.Multiple(() => {
      Assert.That(runs[0], Is.EqualTo((0, "someh\u00e9 \u20ac \ud83d\ude00 %d", "none warned\n")));
      Assert.That(runs.Skip(1).Take(3), Is.EqualTo(new[] { (0, "", ""), (3, "", ""), (255, "", "") }), "no finally runs after the exit");
    });

    var process = runs[4].Output.TrimEnd().Split('\n');
    // Windows has no variable that is set to the empty text for a process .NET starts.
    Assert.That(process[..5], Is.EqualTo(new[] {
      "3 a b \u20ac",
      $"\"h\u00e9\" {(OperatingSystem.IsWindows() ? process[1].Split(' ')[1] : "\"\"")} null",
      "\"h\u00e9\" null",
      "2 runtime error: invalid memory address or nil pointer dereference",
      OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsLinux() ? "linux" : "darwin"
    }), runs[4].Errors);
    Assert.That(Path.IsPathFullyQualified(process[5]) && Path.GetFileNameWithoutExtension(process[5]) == "program", process[5]);

    var draws = runs.Skip(5).Take(2).Select(run => run.Output.TrimEnd().Split('\n')).ToArray();
    foreach (var drawn in draws) {
      Assert.That(drawn[0], Does.StartWith("true true "));
      Assert.That(drawn[1..], Is.EqualTo(new[] { "0 1 64 true", "integer overflow" }));
    }

    Assert.That(draws[0][0], Is.Not.EqualTo(draws[1][0]), "two runs draw other numbers");
    Assert.That(runs[7].Output, Is.EqualTo("true\ntrue true\n3600 false CET\n7200 true CEST\n7200 true CEST\n3600 false CET\n3600 false CET\n"), runs[7].Errors);
  }

}
