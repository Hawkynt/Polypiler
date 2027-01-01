using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Polypiler.Backends.Testing;

/// <summary>What <c>javac</c>, or <c>java</c> where it compiled, gave: the exit code and both outputs.</summary>
internal sealed record JvmRun(int ExitCode, string Output, string Errors);

/// <summary>A <see cref="JvmWorker"/> could not answer; the message says why.</summary>
internal sealed class JvmWorkerFailure(string message) : Exception(message);

/// <summary>
/// One <c>java -Xverify:all</c> that stays alive, compiles source after source with the <c>javac</c> of its
/// own JDK and runs each, so that a test pays for its harness and not for starting two JVMs (#3450).
/// <para>
/// Each harness has a class loader of its own below that of the platform: it sees neither the worker nor
/// an earlier harness. The system properties, the default locale and time zone and the standard streams are
/// those of the start again after it. A worker runs one harness at a time, because all of these belong to
/// the whole process.
/// </para>
/// <para>
/// A request on standard input is the main class, empty to compile only, the class path, the number and
/// the texts of the arguments of <c>javac</c>, none to run without compiling, and the number and the texts of
/// the arguments of <c>main</c>; the answer on standard output is <see cref="Marker"/>, the exit code and both
/// outputs. A text is its length in bytes, a big-endian <c>int</c>, and its UTF-8. A worker that
/// ends, answers outside of this protocol or takes longer than its limit fails the request and is stopped. It
/// ends when its standard input does.
/// </para>
/// <para>
/// The options of the JVM are those of the start, for every request: a test that needs those of a
/// <c>java</c> of its own, a larger stack (<c>-Xss64m</c>) or the second compiler, starts its workers with them (#3692).
/// </para>
/// <para>
/// A worker started with the jar of the Kotlin compiler (<see cref="StartKotlinc"/>, #3799) runs nothing but that compiler, whose
/// classes stay loaded: each request is a <c>K2JVMCompiler</c> of its own, called as its <c>main</c> calls it, without the exit.
/// </para>
/// </summary>
internal sealed class JvmWorker : IDisposable {

  /// <summary>What precedes every answer on standard output.</summary>
  private const string Marker = "\u0001polypiler-jvm\u0001";

  private const string FileName = "JvmWorker.java";

  private const string Source = """
    import java.io.*;
    import java.lang.reflect.*;
    import java.net.*;
    import java.nio.charset.StandardCharsets;
    import java.nio.file.Path;
    import java.util.*;
    import java.util.spi.ToolProvider;

    public class JvmWorker {
      public static void main(String[] args) throws Exception {
        DataInputStream requests = new DataInputStream(new BufferedInputStream(System.in));
        DataOutputStream answers = new DataOutputStream(new BufferedOutputStream(System.out));
        ToolProvider javac = ToolProvider.findFirst("javac").orElseThrow(() -> new IllegalStateException("this JDK has no javac"));
        PrintStream out = System.out;
        PrintStream err = System.err;
        Properties properties = (Properties)System.getProperties().clone();
        Locale locale = Locale.getDefault();
        Locale display = Locale.getDefault(Locale.Category.DISPLAY);
        Locale format = Locale.getDefault(Locale.Category.FORMAT);
        TimeZone zone = TimeZone.getDefault();
        if (args.length > 0) {
          kotlinc = new URLClassLoader(new URL[] { Path.of(args[0]).toUri().toURL() }, ClassLoader.getPlatformClassLoader());
          // A jar without these ends the worker before its first answer.
          kotlincMain = kotlinc.loadClass("org.jetbrains.kotlin.cli.common.CLICompiler").getMethod("doMainNoExit", kotlinc.loadClass("org.jetbrains.kotlin.cli.common.CLICompiler"), String[].class);
          kotlincSetup = kotlinc.loadClass("org.jetbrains.kotlin.cli.jvm.compiler.CompatKt").getMethod("setupIdeaStandaloneExecution");
        }
        answer(answers, 0, new byte[0], new byte[0]);
        while (true) {
          String type;
          try {
            type = text(requests);
          } catch (EOFException end) {
            return;
          }
          String classpath = text(requests);
          String[] arguments = new String[requests.readInt()];
          for (int i = 0; i < arguments.length; i++) arguments[i] = text(requests);
          String[] parameters = new String[requests.readInt()];
          for (int i = 0; i < parameters.length; i++) parameters[i] = text(requests);
          ByteArrayOutputStream output = new ByteArrayOutputStream();
          ByteArrayOutputStream errors = new ByteArrayOutputStream();
          PrintStream outputText = new PrintStream(output, true, "UTF-8");
          PrintStream errorText = new PrintStream(errors, true, "UTF-8");
          int[] exit = { arguments.length == 0 ? 0 : javac.run(outputText, errorText, arguments) };
          if (exit[0] == 0 && !type.isEmpty()) {
            System.setIn(new ByteArrayInputStream(new byte[0]));
            System.setOut(outputText);
            System.setErr(errorText);
            System.setProperty("java.class.path", classpath);
            Thread main = new Thread(() -> exit[0] = kotlinc == null ? run(type, classpath, parameters, errorText) : compile(type, parameters, errorText), "main");
            main.start();
            main.join();
            System.setOut(out);
            System.setErr(err);
            System.setProperties((Properties)properties.clone());
            Locale.setDefault(locale);
            Locale.setDefault(Locale.Category.DISPLAY, display);
            Locale.setDefault(Locale.Category.FORMAT, format);
            TimeZone.setDefault(zone);
          }
          outputText.flush();
          errorText.flush();
          answer(answers, exit[0], output.toByteArray(), errors.toByteArray());
        }
      }

      /** The classes of the Kotlin compiler and of the libraries its manifest names, or null in a worker that runs harnesses. */
      private static ClassLoader kotlinc;
      private static Method kotlincMain;
      private static Method kotlincSetup;

      /** What CLICompiler.doMain does of a new compiler, with its exit code as the result instead of the end of the process. */
      private static int compile(String type, String[] parameters, PrintStream errors) {
        try {
          Thread.currentThread().setContextClassLoader(kotlinc);
          System.setProperty("java.awt.headless", "true");
          System.setProperty("kotlin.colors.enabled", "true");
          kotlincSetup.invoke(null);
          Object exit = kotlincMain.invoke(null, kotlinc.loadClass(type).getConstructor().newInstance(), parameters);
          return (Integer)exit.getClass().getMethod("getCode").invoke(exit);
        } catch (InvocationTargetException problem) {
          problem.getCause().printStackTrace(errors);
        } catch (Throwable problem) {
          problem.printStackTrace(errors);
        }
        return 1;
      }

      private static int run(String type, String classpath, String[] parameters, PrintStream errors) {
        try {
          List<URL> urls = new ArrayList<>();
          for (String entry : classpath.split(File.pathSeparator)) urls.add(Path.of(entry).toUri().toURL());
          try (URLClassLoader loader = new URLClassLoader(urls.toArray(new URL[0]), ClassLoader.getPlatformClassLoader())) {
            Thread.currentThread().setContextClassLoader(loader);
            Method main = loader.loadClass(type).getMethod("main", String[].class);
            main.setAccessible(true);
            main.invoke(null, (Object)parameters);
          }
          return 0;
        } catch (InvocationTargetException problem) {
          problem.getCause().printStackTrace(errors);
        } catch (Throwable problem) {
          problem.printStackTrace(errors);
        }
        return 1;
      }

      private static String text(DataInputStream requests) throws IOException {
        byte[] bytes = new byte[requests.readInt()];
        requests.readFully(bytes);
        return new String(bytes, StandardCharsets.UTF_8);
      }

      private static void answer(DataOutputStream answers, int exit, byte[] output, byte[] errors) throws IOException {
        answers.write("\u0001polypiler-jvm\u0001".getBytes(StandardCharsets.UTF_8));
        answers.writeInt(exit);
        answers.writeInt(output.length);
        answers.write(output);
        answers.writeInt(errors.length);
        answers.write(errors);
        answers.flush();
      }
    }
    """;

  /// <summary>How long a request may take on a machine that does much else.</summary>
  private static readonly TimeSpan _limit = TimeSpan.FromMinutes(5);

  /// <summary>The options of the JVM a worker is started with when the caller names none.</summary>
  /// <remarks>No performance data in /tmp/hsperfdata_*: where that file cannot be used the JVM warns on its
  /// standard output (#1815). No harness runs long enough to earn the second compiler.</remarks>
  public static IReadOnlyList<string> DefaultOptions { get; } = ["-Xverify:all", "-XX:-UsePerfData", "-XX:+UseSerialGC", "-XX:TieredStopAtLevel=1"];

  /// <summary>The folder of the compiled worker by the <c>java</c> that runs it.</summary>
  private static readonly ConcurrentDictionary<string, Lazy<string>> _classes = new(StringComparer.Ordinal);

  /// <summary>The workers no test uses now, by the <c>java</c> and the options they were started with.</summary>
  private static readonly ConcurrentDictionary<string, ConcurrentStack<JvmWorker>> _idle = new(StringComparer.Ordinal);

  private readonly Process _process;
  private readonly Stream _answers;
  private readonly TimeSpan _timeout;
  private readonly StringBuilder _errors = new();
  private readonly Thread _errorReader;
  private bool _isStopped;

  private JvmWorker(Process process, TimeSpan timeout) {
    this._process = process;
    this._answers = new BufferedStream(process.StandardOutput.BaseStream);
    this._timeout = timeout;
    this._errorReader = new(() => {
      while (process.StandardError.ReadLine() is { } line)
        lock (this._errors)
          this._errors.AppendLine(line);
    }) { IsBackground = true, Name = "jvm-worker-err" };
    this._errorReader.Start();
  }

  /// <summary>The process of the worker.</summary>
  public int ProcessId => this._process.Id;

  /// <summary>Whether the worker takes another request.</summary>
  public bool IsAlive => !this._isStopped && !this._process.HasExited;

  /// <summary>The tool of the JDK the unit tests use: the one the runner names, else the one on the path.</summary>
  public static string FindTool(string tool) {
    var file = OperatingSystem.IsWindows() ? tool + ".exe" : tool;
    return new[] { "JAVA_HOME_21_X64", "JAVA_HOME_21_ARM64", "JAVA_HOME_25_X64", "JAVA_HOME" }
      .Select(Environment.GetEnvironmentVariable)
      .Where(home => !string.IsNullOrWhiteSpace(home))
      .Select(home => Path.Combine(home!, "bin", file))
      .FirstOrDefault(File.Exists) ?? tool;
  }

  /// <summary>Compiles and runs in an idle worker, or in a new one where every other is in use.</summary>
  /// <inheritdoc cref="Request"/>
  public static JvmRun Run(string? mainClass, string classPath, params IReadOnlyList<string> javac) => RunOn(FindTool("java"), mainClass, classPath, javac);

  /// <summary>As <see cref="Run"/>, in the JDK of a given <c>java</c>; workers of another one are never used.</summary>
  /// <param name="java">The <c>java</c> of the JDK that compiles and runs.</param>
  /// <inheritdoc cref="Request"/>
  public static JvmRun RunOn(string java, string? mainClass, string classPath, params IReadOnlyList<string> javac)
    => Pooled(java, DefaultOptions, worker => worker.Request(mainClass, classPath, javac));

  /// <summary>Runs compiled classes in an idle worker of a <c>java</c> and options, or in a new one where every other is in use.</summary>
  /// <param name="java">The <c>java</c> to start.</param>
  /// <param name="options">The options of the JVM; workers started with others are never used.</param>
  /// <inheritdoc cref="Execute(string, string, IReadOnlyList{string})"/>
  public static JvmRun ExecuteOn(string java, IReadOnlyList<string> options, string mainClass, string classPath, IReadOnlyList<string> arguments)
    => Pooled(java, options, worker => worker.Execute(mainClass, classPath, arguments));

  private static JvmRun Pooled(string java, IReadOnlyList<string> options, Func<JvmWorker, JvmRun> request) {
    var idle = _idle.GetOrAdd(java + "\0" + string.Join("\0", options), _ => new());
    JvmWorker? worker;
    while (idle.TryPop(out worker) && !worker.IsAlive)
      worker.Dispose();

    worker ??= Start(java, options: options);
    try {
      var run = request(worker);
      idle.Push(worker);
      return run;
    } catch {
      worker.Dispose();
      throw;
    }
  }

  /// <summary>Starts a worker of the caller's own.</summary>
  /// <param name="java">The <c>java</c> to start; that of <see cref="FindTool"/> when not given.</param>
  /// <param name="timeout">How long a request may take; five minutes when not given.</param>
  /// <param name="options">The options of the JVM; <see cref="DefaultOptions"/> when not given.</param>
  /// <exception cref="JvmWorkerFailure">There is no such <c>java</c>, or it has no compiler.</exception>
  public static JvmWorker Start(string? java = null, TimeSpan? timeout = null, IReadOnlyList<string>? options = null)
    => Start(java ?? FindTool("java"), timeout, options ?? DefaultOptions, null, []);

  /// <summary>Starts a worker that runs the Kotlin compiler in process (#3799); its requests are those of <see cref="CompileKotlin"/>.</summary>
  /// <param name="java">The <c>java</c> to start.</param>
  /// <param name="compiler">The <c>kotlin-compiler.jar</c> of the distribution, beside the libraries it takes its class path from.</param>
  /// <param name="directory">The working directory, which the compiler resolves the paths of its arguments against.</param>
  /// <param name="timeout">How long a request may take.</param>
  /// <param name="options">The options of the JVM.</param>
  /// <exception cref="JvmWorkerFailure">There is no such <c>java</c>, or it does not start.</exception>
  public static JvmWorker StartKotlinc(string java, string compiler, string directory, TimeSpan timeout, IReadOnlyList<string> options)
    => Start(java, timeout, options, directory, [compiler]);

  private static JvmWorker Start(string java, TimeSpan? timeout, IReadOnlyList<string> options, string? directory, IReadOnlyList<string> arguments) {
    var classes = _classes.GetOrAdd(java, key => new(() => Compile(key))).Value;
    var start = new ProcessStartInfo(java, [.. options, "-cp", classes, "JvmWorker", .. arguments]) {
      WorkingDirectory = directory ?? "",
      RedirectStandardInput = true,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false
    };
    Process process;
    try {
      process = Process.Start(start)!;
    } catch (Win32Exception exception) {
      throw new JvmWorkerFailure($"'{java}' is required to run the generated classes but could not be started: {exception.Message}");
    }

    var worker = new JvmWorker(process, timeout ?? _limit);
    try {
      // The first answer says that the worker is ready.
      worker.Answer(_limit);
      return worker;
    } catch {
      worker.Dispose();
      throw;
    }
  }

  /// <summary>
  /// Compiles the worker with the <c>javac</c> beside a <c>java</c>, once per process: a worker started from its
  /// source would compile it on every start, which costs more than a dozen runs it then saves (#3692).
  /// </summary>
  /// <returns>The directory of the class, removed when the process ends.</returns>
  private static string Compile(string java) {
    var directory = Path.Combine(Path.GetTempPath(), "polypiler-jvm-worker-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    AppDomain.CurrentDomain.ProcessExit += (_, _) => {
      try {
        Directory.Delete(directory, true);
      } catch (IOException) {
        // A worker that is still starting holds the class open; the folder is in the temporary one.
      } catch (UnauthorizedAccessException) {
        // As above, on Windows.
      }
    };
    var source = Path.Combine(directory, FileName);
    File.WriteAllText(source, Source);
    var folder = Path.GetDirectoryName(java);
    var javac = string.IsNullOrEmpty(folder) ? "javac" : Path.Combine(folder, OperatingSystem.IsWindows() ? "javac.exe" : "javac");
    var compile = new ProcessStartInfo(javac, ["-encoding", "UTF-8", "-d", directory, source]) {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false
    };
    Process process;
    try {
      process = Process.Start(compile)!;
    } catch (Win32Exception exception) {
      throw new JvmWorkerFailure($"'{java}' is required to run the generated classes but its compiler '{javac}' could not be started: {exception.Message}");
    }

    using (process) {
      var errors = process.StandardError.ReadToEndAsync();
      var output = process.StandardOutput.ReadToEnd();
      process.WaitForExit();
      if (process.ExitCode != 0)
        throw new JvmWorkerFailure($"'{javac}' could not compile the JVM worker: {output}{errors.Result}");
    }

    return directory;
  }

  /// <summary>Compiles sources and, where that succeeds and a main class is given, runs it without arguments.</summary>
  /// <param name="mainClass">The class whose <c>main</c> runs, or <c>null</c> to compile only.</param>
  /// <param name="classPath">The directories and archives the run takes classes from.</param>
  /// <param name="javac">The arguments of <c>javac</c>, its own class path among them.</param>
  /// <exception cref="ArgumentException">There are no arguments of <c>javac</c>; <see cref="Execute"/> runs without compiling.</exception>
  /// <exception cref="JvmWorkerFailure">The worker ended, answered outside of the protocol or not in time; it is stopped.</exception>
  public JvmRun Request(string? mainClass, string classPath, params IReadOnlyList<string> javac) {
    // No arguments would have javac print its usage and fail: a compile has at least one.
    if (javac.Count == 0)
      throw new ArgumentException("a compile needs the arguments of javac", nameof(javac));

    return this.Send(mainClass ?? "", classPath, javac, []);
  }

  /// <summary>Runs compiled classes without compiling anything.</summary>
  /// <param name="mainClass">The class whose <c>main</c> runs.</param>
  /// <param name="classPath">The directories and archives the run takes classes from.</param>
  /// <param name="arguments">The arguments of <c>main</c>.</param>
  /// <returns>The exit code, 0 where <c>main</c> returned and 1 where it threw, and both outputs.</returns>
  /// <exception cref="JvmWorkerFailure">The worker ended, answered outside of the protocol or not in time; it is stopped.</exception>
  public JvmRun Execute(string mainClass, string classPath, IReadOnlyList<string> arguments) => this.Send(mainClass, classPath, [], arguments);

  /// <summary>Runs the Kotlin compiler of a worker <see cref="StartKotlinc"/> started.</summary>
  /// <param name="arguments">The arguments of <c>kotlinc</c>.</param>
  /// <returns>The exit code of the compiler and what it wrote.</returns>
  /// <exception cref="JvmWorkerFailure">The worker ended, answered outside of the protocol or not in time; it is stopped.</exception>
  public JvmRun CompileKotlin(IReadOnlyList<string> arguments) => this.Send("org.jetbrains.kotlin.cli.jvm.K2JVMCompiler", "", [], arguments);

  private JvmRun Send(string mainClass, string classPath, IReadOnlyList<string> javac, IReadOnlyList<string> arguments) {
    if (!this.IsAlive)
      throw new JvmWorkerFailure("the JVM worker has stopped");

    using var request = new MemoryStream();
    Write(request, mainClass);
    Write(request, classPath);
    Write(request, javac.Count);
    foreach (var argument in javac)
      Write(request, argument);
    Write(request, arguments.Count);
    foreach (var argument in arguments)
      Write(request, argument);
    try {
      this._process.StandardInput.BaseStream.Write(request.ToArray());
      this._process.StandardInput.BaseStream.Flush();
    } catch (IOException) {
      throw this.Ended();
    }

    return this.Answer(this._timeout);
  }

  /// <summary>Stops the worker.</summary>
  public void Dispose() {
    this.Stop();
    this._errorReader.Join();
    this._process.Dispose();
  }

  /// <summary>Reads one answer on the thread of the caller; the limit stops the worker, which ends the read.</summary>
  private JvmRun Answer(TimeSpan limit) {
    var isLate = false;
    using var timer = new Timer(_ => {
      isLate = true;
      this.Stop();
    }, null, limit, Timeout.InfiniteTimeSpan);
    try {
      var marker = Encoding.UTF8.GetBytes(Marker);
      var start = new byte[marker.Length];
      this._answers.ReadExactly(start, 0, 1);
      if (start[0] == marker[0])
        this._answers.ReadExactly(start, 1, start.Length - 1);
      if (!start.AsSpan().SequenceEqual(marker)) {
        this.Stop();
        using var rest = new MemoryStream();
        rest.Write(start[0] == marker[0] ? start : start.AsSpan(0, 1));
        this._answers.CopyTo(rest);
        throw new JvmWorkerFailure($"the harness wrote past System.out: {Encoding.UTF8.GetString(rest.ToArray()).Split(Marker)[0]}");
      }

      return new(this.ReadInt(), this.ReadText(), this.ReadText());
    } catch (EndOfStreamException) {
      throw isLate ? new JvmWorkerFailure($"the harness did not end within {limit.TotalSeconds:0.###} s; the JVM worker was stopped") : this.Ended();
    }
  }

  private static void Write(Stream request, int value) {
    Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteInt32BigEndian(bytes, value);
    request.Write(bytes);
  }

  private static void Write(Stream request, string text) {
    var bytes = Encoding.UTF8.GetBytes(text);
    Write(request, bytes.Length);
    request.Write(bytes);
  }

  private int ReadInt() {
    Span<byte> bytes = stackalloc byte[4];
    this._answers.ReadExactly(bytes);
    return BinaryPrimitives.ReadInt32BigEndian(bytes);
  }

  private string ReadText() {
    var bytes = new byte[this.ReadInt()];
    this._answers.ReadExactly(bytes);
    return Encoding.UTF8.GetString(bytes);
  }

  /// <summary>The failure of a worker that ended by itself, with what it said last.</summary>
  private JvmWorkerFailure Ended() {
    this._process.WaitForExit();
    this._errorReader.Join();
    lock (this._errors)
      return new($"the JVM worker ended with exit code {this._process.ExitCode}: {this._errors.ToString().Trim()}");
  }

  private void Stop() {
    this._isStopped = true;
    try {
      this._process.Kill(true);
      this._process.WaitForExit();
    } catch (InvalidOperationException) {
      // It ended by itself, or was disposed of.
    }
  }

}
