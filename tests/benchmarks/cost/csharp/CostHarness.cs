// The cost harness of the C# profiles net10.0 and net2.0 (#2201): one source, compiled for net10.0 with NATIVE
// defined, and as C# 2 against the reference assemblies ref-net2-0 without it. The workflow cost-bench.yml runs it;
// `polypiler-tooling cost derive` turns its report into spec/targets/csharp/<profile>/cost.yaml.
//
// Every form of an operation runs as a dependent chain: a loop of n iterations, each applying the form eight times
// to the result of the one before. The time of one application, less that of the same loop with nothing in it, is
// set against Add.u32 measured in the same process. A form whose operation returns a count or swaps bytes has its
// result fed back with an Xor.u32 (x = (uint)(form) ^ k); that xor's time above the empty loop is taken off.
//
// A launch measures every form over a number of rounds and writes the median of each; the report collects the
// launches, which `cost derive` turns into one ratio each by their median. The size of a form is the number of IL
// bytes of the method below that holds it (F_*): for a helper, `call` is the method that calls it and `body` the
// helper itself. Every form allocates nothing.
//
// The helpers are the backend's text of the library functions, as `polypiler translate` emits them for the profile
// (CostHarnessTests compares them). The sequences are the same functions as the inliner writes them in place.
//
// usage: CostHarness <report.json> --machine <text> --runtime <text> --run <url> [--launches 5] [--rounds 15] [--target-ms 10]
//        CostHarness --launch [--rounds 15] [--target-ms 10]

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

public static class CostHarness {

#if NATIVE
  private const string Profile = "net10.0";
#else
  private const string Profile = "net2.0";
#endif

  private const int Unroll = 8;

  private delegate ulong Kernel(int n, ulong seed, ulong key);

  private sealed class Form {
    public readonly string Operation;
    public readonly string Name;
    public readonly bool Glue;
    public readonly string Method;
    public readonly string Helper;
    public readonly Kernel Run;
    public readonly ulong Seed;
    public readonly ulong Key;
    public int Count;

    public Form(string operation, string name, bool glue, string method, string helper, Kernel run, string seed, string key) {
      this.Operation = operation;
      this.Name = name;
      this.Glue = glue;
      this.Method = method;
      this.Helper = helper;
      this.Run = run;
      this.Seed = ulong.Parse(seed, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
      this.Key = ulong.Parse(key, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }
  }

  private static ulong _sink;

  private static List<Form> Forms() {
    List<Form> forms = new List<Form>();
    forms.Add(new Form("loop", "loop", false, "F_Loop", null, new Kernel(K_Loop), "12345678", "0"));
    forms.Add(new Form("Add.u32", "native", false, "F_Add_u32_native", null, new Kernel(K_Add_u32_native), "12345678", "9e3779b9"));
    forms.Add(new Form("Subtract.u32", "native", false, "F_Subtract_u32_native", null, new Kernel(K_Subtract_u32_native), "12345678", "9e3779b9"));
    forms.Add(new Form("And.u32", "native", false, "F_And_u32_native", null, new Kernel(K_And_u32_native), "12345678", "fffffffe"));
    forms.Add(new Form("Or.u32", "native", false, "F_Or_u32_native", null, new Kernel(K_Or_u32_native), "12345678", "80000001"));
    forms.Add(new Form("Xor.u32", "native", false, "F_Xor_u32_native", null, new Kernel(K_Xor_u32_native), "12345678", "9e3779b9"));
    forms.Add(new Form("ShiftLeft.u32", "native", false, "F_ShiftLeft_u32_native", null, new Kernel(K_ShiftLeft_u32_native), "12345678", "1"));
    forms.Add(new Form("ShiftRightLogical.u32", "native", false, "F_ShiftRightLogical_u32_native", null, new Kernel(K_ShiftRightLogical_u32_native), "12345678", "1"));
    forms.Add(new Form("Multiply.u32", "native", false, "F_Multiply_u32_native", null, new Kernel(K_Multiply_u32_native), "12345678", "9e3779b9"));
    forms.Add(new Form("Add.u64", "native", false, "F_Add_u64_native", null, new Kernel(K_Add_u64_native), "0123456789abcdef", "9e3779b97f4a7c15"));
    forms.Add(new Form("Subtract.u64", "native", false, "F_Subtract_u64_native", null, new Kernel(K_Subtract_u64_native), "0123456789abcdef", "9e3779b97f4a7c15"));
    forms.Add(new Form("And.u64", "native", false, "F_And_u64_native", null, new Kernel(K_And_u64_native), "0123456789abcdef", "fffffffffffffffe"));
    forms.Add(new Form("Or.u64", "native", false, "F_Or_u64_native", null, new Kernel(K_Or_u64_native), "0123456789abcdef", "8000000000000001"));
    forms.Add(new Form("Xor.u64", "native", false, "F_Xor_u64_native", null, new Kernel(K_Xor_u64_native), "0123456789abcdef", "9e3779b97f4a7c15"));
    forms.Add(new Form("ShiftLeft.u64", "native", false, "F_ShiftLeft_u64_native", null, new Kernel(K_ShiftLeft_u64_native), "0123456789abcdef", "1"));
    forms.Add(new Form("ShiftRightLogical.u64", "native", false, "F_ShiftRightLogical_u64_native", null, new Kernel(K_ShiftRightLogical_u64_native), "0123456789abcdef", "1"));
    forms.Add(new Form("Multiply.u64", "native", false, "F_Multiply_u64_native", null, new Kernel(K_Multiply_u64_native), "0123456789abcdef", "9e3779b97f4a7c15"));
#if NATIVE
    forms.Add(new Form("RotateLeft.u32", "native", false, "F_RotateLeft_u32_native", null, new Kernel(K_RotateLeft_u32_native), "12345678", "d"));
#endif
    forms.Add(new Form("RotateLeft.u32", "sequence", false, "F_RotateLeft_u32_sequence", null, new Kernel(K_RotateLeft_u32_sequence), "12345678", "d"));
    forms.Add(new Form("RotateLeft.u32", "helper", false, "F_RotateLeft_u32_helper", "RotateLeft32", new Kernel(K_RotateLeft_u32_helper), "12345678", "d"));
#if NATIVE
    forms.Add(new Form("RotateRight.u32", "native", false, "F_RotateRight_u32_native", null, new Kernel(K_RotateRight_u32_native), "12345678", "d"));
#endif
    forms.Add(new Form("RotateRight.u32", "sequence", false, "F_RotateRight_u32_sequence", null, new Kernel(K_RotateRight_u32_sequence), "12345678", "d"));
    forms.Add(new Form("RotateRight.u32", "helper", false, "F_RotateRight_u32_helper", "RotateRight32", new Kernel(K_RotateRight_u32_helper), "12345678", "d"));
#if NATIVE
    forms.Add(new Form("PopCount.u32", "native", true, "F_PopCount_u32_native", null, new Kernel(K_PopCount_u32_native), "12345678", "9e3779b9"));
#endif
    forms.Add(new Form("PopCount.u32", "sequence", true, "F_PopCount_u32_sequence", null, new Kernel(K_PopCount_u32_sequence), "12345678", "9e3779b9"));
    forms.Add(new Form("PopCount.u32", "helper", true, "F_PopCount_u32_helper", "PopCount32", new Kernel(K_PopCount_u32_helper), "12345678", "9e3779b9"));
#if NATIVE
    forms.Add(new Form("LeadingZeroCount.u32", "native", true, "F_LeadingZeroCount_u32_native", null, new Kernel(K_LeadingZeroCount_u32_native), "12345678", "9e3779b9"));
#endif
    forms.Add(new Form("LeadingZeroCount.u32", "sequence", true, "F_LeadingZeroCount_u32_sequence", null, new Kernel(K_LeadingZeroCount_u32_sequence), "12345678", "9e3779b9"));
    forms.Add(new Form("LeadingZeroCount.u32", "helper", true, "F_LeadingZeroCount_u32_helper", "LeadingZeroCount32", new Kernel(K_LeadingZeroCount_u32_helper), "12345678", "9e3779b9"));
#if NATIVE
    forms.Add(new Form("TrailingZeroCount.u32", "native", true, "F_TrailingZeroCount_u32_native", null, new Kernel(K_TrailingZeroCount_u32_native), "12345678", "9e3779b9"));
#endif
    forms.Add(new Form("TrailingZeroCount.u32", "sequence", true, "F_TrailingZeroCount_u32_sequence", null, new Kernel(K_TrailingZeroCount_u32_sequence), "12345678", "9e3779b9"));
    forms.Add(new Form("TrailingZeroCount.u32", "helper", true, "F_TrailingZeroCount_u32_helper", "TrailingZeroCount32", new Kernel(K_TrailingZeroCount_u32_helper), "12345678", "9e3779b9"));
#if NATIVE
    forms.Add(new Form("ByteSwap.u32", "native", true, "F_ByteSwap_u32_native", null, new Kernel(K_ByteSwap_u32_native), "12345678", "9e3779b9"));
#endif
    forms.Add(new Form("ByteSwap.u32", "sequence", true, "F_ByteSwap_u32_sequence", null, new Kernel(K_ByteSwap_u32_sequence), "12345678", "9e3779b9"));
    forms.Add(new Form("ByteSwap.u32", "helper", true, "F_ByteSwap_u32_helper", "ByteSwap32", new Kernel(K_ByteSwap_u32_helper), "12345678", "9e3779b9"));
    return forms;
  }

  public static int Main(string[] args) {
    Dictionary<string, string> options = new Dictionary<string, string>();
    string report = null;
    bool launch = false;
    for (int i = 0; i < args.Length; i++) {
      if (args[i] == "--launch")
        launch = true;
      else if (args[i].StartsWith("--") && i + 1 < args.Length)
        options[args[i].Substring(2)] = args[++i];
      else
        report = args[i];
    }
    int rounds = Option(options, "rounds", 15);
    int targetMs = Option(options, "target-ms", 10);
    if (launch) {
      Measure(rounds, targetMs);
      return 0;
    }
    if (report == null) {
      Console.Error.WriteLine("usage: CostHarness <report.json> --machine <text> --runtime <text> --run <url> [--launches 5] [--rounds 15] [--target-ms 10]");
      return 2;
    }
    Report(report, Option(options, "launches", 5), rounds, targetMs, Text(options, "machine"), Text(options, "runtime"), Text(options, "run"));
    return 0;
  }

  private static int Option(Dictionary<string, string> options, string name, int fallback) {
    string value;
    return options.TryGetValue(name, out value) ? int.Parse(value, CultureInfo.InvariantCulture) : fallback;
  }

  private static string Text(Dictionary<string, string> options, string name) {
    string value;
    return options.TryGetValue(name, out value) ? value : "";
  }

  // ---------------------------------------------------------------- one launch

  private static double Time(Form form, int n) {
    Stopwatch watch = Stopwatch.StartNew();
    _sink += form.Run(n, form.Seed, form.Key);
    watch.Stop();
    return watch.Elapsed.TotalMilliseconds;
  }

  private static void Calibrate(Form form, int targetMs) {
    int n = 64;
    for (;;) {
      double elapsed = Time(form, n);
      if (elapsed >= targetMs / 2.0 || n >= (1 << 28)) {
        double scaled = n * (targetMs / Math.Max(elapsed, 0.001));
        form.Count = (int)Math.Max(1.0, Math.Min(scaled, (double)(1 << 28)));
        return;
      }
      n *= 2;
    }
  }

  private static void Measure(int rounds, int targetMs) {
    List<Form> forms = Forms();
    Agree(forms);
    foreach (Form form in forms)
      Calibrate(form, targetMs);
    // Warm up: the tiered JIT of net10.0 promotes a method after 30 calls and a pause.
    for (int pass = 0; pass < 3; pass++) {
      foreach (Form form in forms)
        for (int call = 0; call < 12; call++)
          Time(form, Math.Max(1, form.Count / 16));
      System.Threading.Thread.Sleep(200);
    }

    Form loop = Find(forms, "loop", "loop");
    Form xor = Find(forms, "Xor.u32", "native");
    Dictionary<Form, List<double>> times = new Dictionary<Form, List<double>>();
    foreach (Form form in forms)
      times[form] = new List<double>();
    for (int round = 0; round < rounds; round++) {
      Dictionary<Form, double> nanoseconds = new Dictionary<Form, double>();
      foreach (Form form in forms)
        nanoseconds[form] = Time(form, form.Count) * 1e6 / ((double)form.Count * Unroll);
      double glue = nanoseconds[xor] - nanoseconds[loop];
      foreach (Form form in forms)
        times[form].Add(form.Glue ? nanoseconds[form] - glue : nanoseconds[form]);
    }
    foreach (Form form in forms)
      Console.WriteLine(form.Operation + "\t" + form.Name + "\t" + Number(Median(times[form])));
    Console.WriteLine("sink\t" + _sink.ToString(CultureInfo.InvariantCulture));
  }

  // Every form of an operation computes the same chain; a form that does not is a wrong copy.
  private static void Agree(List<Form> forms) {
    Dictionary<string, ulong> first = new Dictionary<string, ulong>();
    foreach (Form form in forms) {
      ulong result = form.Run(1000, form.Seed, form.Key);
      ulong expected;
      if (!first.TryGetValue(form.Operation, out expected))
        first[form.Operation] = result;
      else if (expected != result)
        throw new InvalidOperationException(form.Operation + " " + form.Name + " computes " + result + ", another form " + expected);
    }
  }

  private static Form Find(List<Form> forms, string operation, string name) {
    foreach (Form form in forms)
      if (form.Operation == operation && form.Name == name)
        return form;
    throw new InvalidOperationException(operation + " " + name);
  }

  private static double Median(List<double> values) {
    List<double> sorted = new List<double>(values);
    sorted.Sort();
    int middle = sorted.Count / 2;
    return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
  }

  private static string Number(double value) {
    return Math.Round(value, 4).ToString("0.0###", CultureInfo.InvariantCulture);
  }

  // ---------------------------------------------------------------- the report

  private static void Report(string path, int launches, int rounds, int targetMs, string machine, string runtime, string run) {
    List<Form> forms = Forms();
    List<Dictionary<string, double>> results = new List<Dictionary<string, double>>();
    for (int launch = 0; launch < launches; launch++)
      results.Add(Launch(rounds, targetMs));

    StringBuilder json = new StringBuilder();
    json.Append("{\n");
    json.Append("  \"format\": 1,\n");
    json.Append("  \"language\": \"csharp\",\n");
    json.Append("  \"profile\": " + Quote(Profile) + ",\n");
    json.Append("  \"machine\": " + Quote(machine) + ",\n");
    json.Append("  \"runtime\": " + Quote(runtime) + ",\n");
    json.Append("  \"clr\": " + Quote(Environment.Version.ToString()) + ",\n");
    json.Append("  \"run\": " + Quote(run) + ",\n");
    json.Append("  \"method\": { \"launches\": " + launches + ", \"rounds\": " + rounds + ", \"targetMs\": " + targetMs + ", \"unroll\": " + Unroll
      + ", \"baseline\": \"Add.u32\", \"size\": \"IL bytes\" },\n");
    json.Append("  \"launches\": [\n");
    for (int launch = 0; launch < results.Count; launch++) {
      json.Append("    { \"loop\": " + Number(results[launch]["loop loop"]) + ", \"forms\": {");
      string operation = null;
      bool first = true;
      foreach (Form form in forms) {
        if (form.Operation == "loop")
          continue;
        if (form.Operation != operation) {
          json.Append(operation == null ? " " : " }, ");
          json.Append(Quote(form.Operation) + ": { ");
          operation = form.Operation;
          first = true;
        }
        json.Append((first ? "" : ", ") + Quote(form.Name) + ": " + Number(results[launch][form.Operation + " " + form.Name]));
        first = false;
      }
      json.Append(" } } }" + (launch + 1 < results.Count ? "," : "") + "\n");
    }
    json.Append("  ],\n");
    json.Append("  \"forms\": {\n");
    string current = null;
    foreach (Form form in forms) {
      if (form.Operation == "loop")
        continue;
      if (form.Operation != current) {
        if (current != null)
          json.Append("\n    },\n");
        json.Append("    " + Quote(form.Operation) + ": {\n");
        current = form.Operation;
      } else {
        json.Append(",\n");
      }
      string spread = Number(Spread(results, form));
      string glue = form.Glue ? ", \"glue\": \"Xor.u32\"" : "";
      if (form.Helper != null)
        json.Append("      \"helper\": { \"call\": { \"size\": " + Size(form.Method) + ", \"allocations\": 0 }, \"body\": { \"size\": " + Size(form.Helper)
          + ", \"allocations\": 0 }, \"spread\": " + spread + glue + " }");
      else
        json.Append("      " + Quote(form.Name) + ": { \"size\": " + Size(form.Method) + ", \"allocations\": 0, \"spread\": " + spread + glue + " }");
    }
    json.Append("\n    }\n  }\n}\n");
    File.WriteAllText(path, json.ToString(), new UTF8Encoding(false));
  }

  private static Dictionary<string, double> Launch(int rounds, int targetMs) {
    string host = Process.GetCurrentProcess().MainModule.FileName;
    string self = Assembly.GetEntryAssembly().Location;
    string arguments = "--launch --rounds " + rounds + " --target-ms " + targetMs;
    ProcessStartInfo start = Path.GetFileNameWithoutExtension(host).ToLowerInvariant() == "dotnet"
      ? new ProcessStartInfo(host, "\"" + self + "\" " + arguments)
      : new ProcessStartInfo(host, arguments);
    start.UseShellExecute = false;
    start.RedirectStandardOutput = true;
    Process process = Process.Start(start);
    string output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    if (process.ExitCode != 0)
      throw new InvalidOperationException("a launch exited with " + process.ExitCode);

    Dictionary<string, double> result = new Dictionary<string, double>();
    foreach (string line in output.Split('\n')) {
      string[] fields = line.Trim().Split('\t');
      if (fields.Length == 3)
        result[fields[0] + " " + fields[1]] = double.Parse(fields[2], CultureInfo.InvariantCulture);
    }
    return result;
  }

  private static double Spread(List<Dictionary<string, double>> results, Form form) {
    List<double> ratios = new List<double>();
    foreach (Dictionary<string, double> result in results) {
      double loop = result["loop loop"];
      ratios.Add((result[form.Operation + " " + form.Name] - loop) / (result["Add.u32 native"] - loop));
    }
    ratios.Sort();
    double median = Median(ratios);
    return median == 0 ? 0 : (ratios[ratios.Count - 1] - ratios[0]) / Math.Abs(median);
  }

  private static int Size(string method) {
    MethodInfo info = typeof(CostHarness).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static);
    return info.GetMethodBody().GetILAsByteArray().Length;
  }

  private static string Quote(string text) {
    StringBuilder result = new StringBuilder("\"");
    foreach (char c in text) {
      if (c == '"' || c == '\\')
        result.Append('\\').Append(c);
      else if (c < ' ')
        result.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
      else
        result.Append(c);
    }
    return result.Append('"').ToString();
  }

  // ---------------------------------------------------------------- the forms, one method each

  private static uint F_Add_u32_native(uint x, uint k) {
    unchecked {
      return x + k;
    }
  }

  private static uint F_Subtract_u32_native(uint x, uint k) {
    unchecked {
      return x - k;
    }
  }

  private static uint F_And_u32_native(uint x, uint k) {
    unchecked {
      return x & k;
    }
  }

  private static uint F_Or_u32_native(uint x, uint k) {
    unchecked {
      return x | k;
    }
  }

  private static uint F_Xor_u32_native(uint x, uint k) {
    unchecked {
      return x ^ k;
    }
  }

  private static uint F_ShiftLeft_u32_native(uint x, int k) {
    unchecked {
      return x << k;
    }
  }

  private static uint F_ShiftRightLogical_u32_native(uint x, int k) {
    unchecked {
      return x >> k;
    }
  }

  private static uint F_Multiply_u32_native(uint x, uint k) {
    unchecked {
      return x * k;
    }
  }

  private static ulong F_Add_u64_native(ulong x, ulong k) {
    unchecked {
      return x + k;
    }
  }

  private static ulong F_Subtract_u64_native(ulong x, ulong k) {
    unchecked {
      return x - k;
    }
  }

  private static ulong F_And_u64_native(ulong x, ulong k) {
    unchecked {
      return x & k;
    }
  }

  private static ulong F_Or_u64_native(ulong x, ulong k) {
    unchecked {
      return x | k;
    }
  }

  private static ulong F_Xor_u64_native(ulong x, ulong k) {
    unchecked {
      return x ^ k;
    }
  }

  private static ulong F_ShiftLeft_u64_native(ulong x, int k) {
    unchecked {
      return x << k;
    }
  }

  private static ulong F_ShiftRightLogical_u64_native(ulong x, int k) {
    unchecked {
      return x >> k;
    }
  }

  private static ulong F_Multiply_u64_native(ulong x, ulong k) {
    unchecked {
      return x * k;
    }
  }

#if NATIVE
  private static uint F_RotateLeft_u32_native(uint x, int k) {
    unchecked {
      return global::System.Numerics.BitOperations.RotateLeft(x, k);
    }
  }
#endif
  private static uint F_RotateLeft_u32_sequence(uint x, int k) {
    unchecked {
      return (x << k) | (x >> (-k & 31));
    }
  }

  private static uint F_RotateLeft_u32_helper(uint x, int k) {
    unchecked {
      return RotateLeft32(x, k);
    }
  }

#if NATIVE
  private static uint F_RotateRight_u32_native(uint x, int k) {
    unchecked {
      return global::System.Numerics.BitOperations.RotateRight(x, k);
    }
  }
#endif
  private static uint F_RotateRight_u32_sequence(uint x, int k) {
    unchecked {
      return (x >> k) | (x << (-k & 31));
    }
  }

  private static uint F_RotateRight_u32_helper(uint x, int k) {
    unchecked {
      return RotateRight32(x, k);
    }
  }

#if NATIVE
  private static int F_PopCount_u32_native(uint x) {
    unchecked {
      return global::System.Numerics.BitOperations.PopCount(x);
    }
  }
#endif
  private static int F_PopCount_u32_sequence(uint x) {
    unchecked {
      uint value = x;
      value = value - ((value >> 1) & 1431655765u);
      value = (value & 858993459u) + ((value >> 2) & 858993459u);
      value = (value + (value >> 4)) & 252645135u;
      return (int)((value * 16843009u) >> 24);
    }
  }

  private static int F_PopCount_u32_helper(uint x) {
    unchecked {
      return PopCount32(x);
    }
  }

#if NATIVE
  private static int F_LeadingZeroCount_u32_native(uint x) {
    unchecked {
      return global::System.Numerics.BitOperations.LeadingZeroCount(x);
    }
  }
#endif
  private static int F_LeadingZeroCount_u32_sequence(uint x) {
    unchecked {
      int leadingZeroCount32;
      uint value = x;
      if (value == 0u) {
        leadingZeroCount32 = 32;
      } else {
        int count = 0;
        if (value <= 65535u) {
          count = 16;
          value = value << 16;
        }
        if (value <= 16777215u) {
          count = count + 8;
          value = value << 8;
        }
        if (value <= 268435455u) {
          count = count + 4;
          value = value << 4;
        }
        if (value <= 1073741823u) {
          count = count + 2;
          value = value << 2;
        }
        leadingZeroCount32 = (value <= 2147483647u) ? (count + 1) : count;
      }
      return leadingZeroCount32;
    }
  }

  private static int F_LeadingZeroCount_u32_helper(uint x) {
    unchecked {
      return LeadingZeroCount32(x);
    }
  }

#if NATIVE
  private static int F_TrailingZeroCount_u32_native(uint x) {
    unchecked {
      return global::System.Numerics.BitOperations.TrailingZeroCount(x);
    }
  }
#endif
  private static int F_TrailingZeroCount_u32_sequence(uint x) {
    unchecked {
      int trailingZeroCount32;
      uint value = x;
      if (value == 0u) {
        trailingZeroCount32 = 32;
      } else {
        int count = 0;
        if ((value & 65535u) == 0u) {
          count = 16;
          value = value >> 16;
        }
        if ((value & 255u) == 0u) {
          count = count + 8;
          value = value >> 8;
        }
        if ((value & 15u) == 0u) {
          count = count + 4;
          value = value >> 4;
        }
        if ((value & 3u) == 0u) {
          count = count + 2;
          value = value >> 2;
        }
        trailingZeroCount32 = ((value & 1u) == 0u) ? (count + 1) : count;
      }
      return trailingZeroCount32;
    }
  }

  private static int F_TrailingZeroCount_u32_helper(uint x) {
    unchecked {
      return TrailingZeroCount32(x);
    }
  }

#if NATIVE
  private static uint F_ByteSwap_u32_native(uint x) {
    unchecked {
      return global::System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(x);
    }
  }
#endif
  private static uint F_ByteSwap_u32_sequence(uint x) {
    unchecked {
      return (((x << 24) | ((x & 65280u) << 8)) | ((x >> 8) & 65280u)) | (x >> 24);
    }
  }

  private static uint F_ByteSwap_u32_helper(uint x) {
    unchecked {
      return ByteSwap32(x);
    }
  }

  // ---------------------------------------------------------------- the helpers, as the backend emits them

#if NATIVE
  private static uint RotateLeft32(uint value, int count) => unchecked((value << count) | (value >> (-count & 31)));

  private static uint RotateRight32(uint value, int count) => unchecked((value >> count) | (value << (-count & 31)));

  private static uint ByteSwap32(uint value) => (((value << 24) | ((value & 65280u) << 8)) | ((value >> 8) & 65280u)) | (value >> 24);

#else
  private static uint RotateLeft32(uint value, int count) {
    unchecked {
      return (value << count) | (value >> (-count & 31));
    }
  }

  private static uint RotateRight32(uint value, int count) {
    unchecked {
      return (value >> count) | (value << (-count & 31));
    }
  }

  private static uint ByteSwap32(uint value) {
    return (((value << 24) | ((value & 65280u) << 8)) | ((value >> 8) & 65280u)) | (value >> 24);
  }

#endif
  private static int PopCount32(uint value) {
    unchecked {
      value = value - ((value >> 1) & 1431655765u);
      value = (value & 858993459u) + ((value >> 2) & 858993459u);
      value = (value + (value >> 4)) & 252645135u;
      return (int)((value * 16843009u) >> 24);
    }
  }

  private static int LeadingZeroCount32(uint value) {
    unchecked {
      if (value == 0u) {
        return 32;
      }
      int count = 0;
      if (value <= 65535u) {
        count = count + 16;
        value = value << 16;
      }
      if (value <= 16777215u) {
        count = count + 8;
        value = value << 8;
      }
      if (value <= 268435455u) {
        count = count + 4;
        value = value << 4;
      }
      if (value <= 1073741823u) {
        count = count + 2;
        value = value << 2;
      }
      return (value <= 2147483647u) ? (count + 1) : count;
    }
  }

  private static int TrailingZeroCount32(uint value) {
    unchecked {
      if (value == 0u) {
        return 32;
      }
      int count = 0;
      if ((value & 65535u) == 0u) {
        count = count + 16;
        value = value >> 16;
      }
      if ((value & 255u) == 0u) {
        count = count + 8;
        value = value >> 8;
      }
      if ((value & 15u) == 0u) {
        count = count + 4;
        value = value >> 4;
      }
      if ((value & 3u) == 0u) {
        count = count + 2;
        value = value >> 2;
      }
      return ((value & 1u) == 0u) ? (count + 1) : count;
    }
  }

  // ---------------------------------------------------------------- the kernels: a dependent chain each

  private static ulong K_Loop(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      for (int i = 0; i < n; i++) {
      }
      return x;
    }
  }

  private static ulong K_Add_u32_native(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      uint k = (uint)key;
      for (int i = 0; i < n; i++) {
        {
          x = x + k;
        }
        {
          x = x + k;
        }
        {
          x = x + k;
        }
        {
          x = x + k;
        }
        {
          x = x + k;
        }
        {
          x = x + k;
        }
        {
          x = x + k;
        }
        {
          x = x + k;
        }
      }
      return x;
    }
  }

  private static ulong K_Subtract_u32_native(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      uint k = (uint)key;
      for (int i = 0; i < n; i++) {
        {
          x = x - k;
        }
        {
          x = x - k;
        }
        {
          x = x - k;
        }
        {
          x = x - k;
        }
        {
          x = x - k;
        }
        {
          x = x - k;
        }
        {
          x = x - k;
        }
        {
          x = x - k;
        }
      }
      return x;
    }
  }

  private static ulong K_And_u32_native(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      uint k = (uint)key;
      for (int i = 0; i < n; i++) {
        {
          x = x & k;
        }
        {
          x = x & k;
        }
        {
          x = x & k;
        }
        {
          x = x & k;
        }
        {
          x = x & k;
        }
        {
          x = x & k;
        }
        {
          x = x & k;
        }
        {
          x = x & k;
        }
      }
      return x;
    }
  }

  private static ulong K_Or_u32_native(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      uint k = (uint)key;
      for (int i = 0; i < n; i++) {
        {
          x = x | k;
        }
        {
          x = x | k;
        }
        {
          x = x | k;
        }
        {
          x = x | k;
        }
        {
          x = x | k;
        }
        {
          x = x | k;
        }
        {
          x = x | k;
        }
        {
          x = x | k;
        }
      }
      return x;
    }
  }

  private static ulong K_Xor_u32_native(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      uint k = (uint)key;
      for (int i = 0; i < n; i++) {
        {
          x = x ^ k;
        }
        {
          x = x ^ k;
        }
        {
          x = x ^ k;
        }
        {
          x = x ^ k;
        }
        {
          x = x ^ k;
        }
        {
          x = x ^ k;
        }
        {
          x = x ^ k;
        }
        {
          x = x ^ k;
        }
      }
      return x;
    }
  }

  private static ulong K_ShiftLeft_u32_native(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      int k = (int)key;
      for (int i = 0; i < n; i++) {
        {
          x = x << k;
        }
        {
          x = x << k;
        }
        {
          x = x << k;
        }
        {
          x = x << k;
        }
        {
          x = x << k;
        }
        {
          x = x << k;
        }
        {
          x = x << k;
        }
        {
          x = x << k;
        }
      }
      return x;
    }
  }

  private static ulong K_ShiftRightLogical_u32_native(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      int k = (int)key;
      for (int i = 0; i < n; i++) {
        {
          x = x >> k;
        }
        {
          x = x >> k;
        }
        {
          x = x >> k;
        }
        {
          x = x >> k;
        }
        {
          x = x >> k;
        }
        {
          x = x >> k;
        }
        {
          x = x >> k;
        }
        {
          x = x >> k;
        }
      }
      return x;
    }
  }

  private static ulong K_Multiply_u32_native(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      uint k = (uint)key;
      for (int i = 0; i < n; i++) {
        {
          x = x * k;
        }
        {
          x = x * k;
        }
        {
          x = x * k;
        }
        {
          x = x * k;
        }
        {
          x = x * k;
        }
        {
          x = x * k;
        }
        {
          x = x * k;
        }
        {
          x = x * k;
        }
      }
      return x;
    }
  }

  private static ulong K_Add_u64_native(int n, ulong seed, ulong key) {
    unchecked {
      ulong x = seed;
      ulong k = key;
      for (int i = 0; i < n; i++) {
        {
          x = x + k;
        }
        {
          x = x + k;
        }
        {
          x = x + k;
        }
        {
          x = x + k;
        }
        {
          x = x + k;
        }
        {
          x = x + k;
        }
        {
          x = x + k;
        }
        {
          x = x + k;
        }
      }
      return x;
    }
  }

  private static ulong K_Subtract_u64_native(int n, ulong seed, ulong key) {
    unchecked {
      ulong x = seed;
      ulong k = key;
      for (int i = 0; i < n; i++) {
        {
          x = x - k;
        }
        {
          x = x - k;
        }
        {
          x = x - k;
        }
        {
          x = x - k;
        }
        {
          x = x - k;
        }
        {
          x = x - k;
        }
        {
          x = x - k;
        }
        {
          x = x - k;
        }
      }
      return x;
    }
  }

  private static ulong K_And_u64_native(int n, ulong seed, ulong key) {
    unchecked {
      ulong x = seed;
      ulong k = key;
      for (int i = 0; i < n; i++) {
        {
          x = x & k;
        }
        {
          x = x & k;
        }
        {
          x = x & k;
        }
        {
          x = x & k;
        }
        {
          x = x & k;
        }
        {
          x = x & k;
        }
        {
          x = x & k;
        }
        {
          x = x & k;
        }
      }
      return x;
    }
  }

  private static ulong K_Or_u64_native(int n, ulong seed, ulong key) {
    unchecked {
      ulong x = seed;
      ulong k = key;
      for (int i = 0; i < n; i++) {
        {
          x = x | k;
        }
        {
          x = x | k;
        }
        {
          x = x | k;
        }
        {
          x = x | k;
        }
        {
          x = x | k;
        }
        {
          x = x | k;
        }
        {
          x = x | k;
        }
        {
          x = x | k;
        }
      }
      return x;
    }
  }

  private static ulong K_Xor_u64_native(int n, ulong seed, ulong key) {
    unchecked {
      ulong x = seed;
      ulong k = key;
      for (int i = 0; i < n; i++) {
        {
          x = x ^ k;
        }
        {
          x = x ^ k;
        }
        {
          x = x ^ k;
        }
        {
          x = x ^ k;
        }
        {
          x = x ^ k;
        }
        {
          x = x ^ k;
        }
        {
          x = x ^ k;
        }
        {
          x = x ^ k;
        }
      }
      return x;
    }
  }

  private static ulong K_ShiftLeft_u64_native(int n, ulong seed, ulong key) {
    unchecked {
      ulong x = seed;
      int k = (int)key;
      for (int i = 0; i < n; i++) {
        {
          x = x << k;
        }
        {
          x = x << k;
        }
        {
          x = x << k;
        }
        {
          x = x << k;
        }
        {
          x = x << k;
        }
        {
          x = x << k;
        }
        {
          x = x << k;
        }
        {
          x = x << k;
        }
      }
      return x;
    }
  }

  private static ulong K_ShiftRightLogical_u64_native(int n, ulong seed, ulong key) {
    unchecked {
      ulong x = seed;
      int k = (int)key;
      for (int i = 0; i < n; i++) {
        {
          x = x >> k;
        }
        {
          x = x >> k;
        }
        {
          x = x >> k;
        }
        {
          x = x >> k;
        }
        {
          x = x >> k;
        }
        {
          x = x >> k;
        }
        {
          x = x >> k;
        }
        {
          x = x >> k;
        }
      }
      return x;
    }
  }

  private static ulong K_Multiply_u64_native(int n, ulong seed, ulong key) {
    unchecked {
      ulong x = seed;
      ulong k = key;
      for (int i = 0; i < n; i++) {
        {
          x = x * k;
        }
        {
          x = x * k;
        }
        {
          x = x * k;
        }
        {
          x = x * k;
        }
        {
          x = x * k;
        }
        {
          x = x * k;
        }
        {
          x = x * k;
        }
        {
          x = x * k;
        }
      }
      return x;
    }
  }

#if NATIVE
  private static ulong K_RotateLeft_u32_native(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      int k = (int)key;
      for (int i = 0; i < n; i++) {
        {
          x = global::System.Numerics.BitOperations.RotateLeft(x, k);
        }
        {
          x = global::System.Numerics.BitOperations.RotateLeft(x, k);
        }
        {
          x = global::System.Numerics.BitOperations.RotateLeft(x, k);
        }
        {
          x = global::System.Numerics.BitOperations.RotateLeft(x, k);
        }
        {
          x = global::System.Numerics.BitOperations.RotateLeft(x, k);
        }
        {
          x = global::System.Numerics.BitOperations.RotateLeft(x, k);
        }
        {
          x = global::System.Numerics.BitOperations.RotateLeft(x, k);
        }
        {
          x = global::System.Numerics.BitOperations.RotateLeft(x, k);
        }
      }
      return x;
    }
  }
#endif
  private static ulong K_RotateLeft_u32_sequence(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      int k = (int)key;
      for (int i = 0; i < n; i++) {
        {
          x = (x << k) | (x >> (-k & 31));
        }
        {
          x = (x << k) | (x >> (-k & 31));
        }
        {
          x = (x << k) | (x >> (-k & 31));
        }
        {
          x = (x << k) | (x >> (-k & 31));
        }
        {
          x = (x << k) | (x >> (-k & 31));
        }
        {
          x = (x << k) | (x >> (-k & 31));
        }
        {
          x = (x << k) | (x >> (-k & 31));
        }
        {
          x = (x << k) | (x >> (-k & 31));
        }
      }
      return x;
    }
  }

  private static ulong K_RotateLeft_u32_helper(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      int k = (int)key;
      for (int i = 0; i < n; i++) {
        {
          x = RotateLeft32(x, k);
        }
        {
          x = RotateLeft32(x, k);
        }
        {
          x = RotateLeft32(x, k);
        }
        {
          x = RotateLeft32(x, k);
        }
        {
          x = RotateLeft32(x, k);
        }
        {
          x = RotateLeft32(x, k);
        }
        {
          x = RotateLeft32(x, k);
        }
        {
          x = RotateLeft32(x, k);
        }
      }
      return x;
    }
  }

#if NATIVE
  private static ulong K_RotateRight_u32_native(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      int k = (int)key;
      for (int i = 0; i < n; i++) {
        {
          x = global::System.Numerics.BitOperations.RotateRight(x, k);
        }
        {
          x = global::System.Numerics.BitOperations.RotateRight(x, k);
        }
        {
          x = global::System.Numerics.BitOperations.RotateRight(x, k);
        }
        {
          x = global::System.Numerics.BitOperations.RotateRight(x, k);
        }
        {
          x = global::System.Numerics.BitOperations.RotateRight(x, k);
        }
        {
          x = global::System.Numerics.BitOperations.RotateRight(x, k);
        }
        {
          x = global::System.Numerics.BitOperations.RotateRight(x, k);
        }
        {
          x = global::System.Numerics.BitOperations.RotateRight(x, k);
        }
      }
      return x;
    }
  }
#endif
  private static ulong K_RotateRight_u32_sequence(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      int k = (int)key;
      for (int i = 0; i < n; i++) {
        {
          x = (x >> k) | (x << (-k & 31));
        }
        {
          x = (x >> k) | (x << (-k & 31));
        }
        {
          x = (x >> k) | (x << (-k & 31));
        }
        {
          x = (x >> k) | (x << (-k & 31));
        }
        {
          x = (x >> k) | (x << (-k & 31));
        }
        {
          x = (x >> k) | (x << (-k & 31));
        }
        {
          x = (x >> k) | (x << (-k & 31));
        }
        {
          x = (x >> k) | (x << (-k & 31));
        }
      }
      return x;
    }
  }

  private static ulong K_RotateRight_u32_helper(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      int k = (int)key;
      for (int i = 0; i < n; i++) {
        {
          x = RotateRight32(x, k);
        }
        {
          x = RotateRight32(x, k);
        }
        {
          x = RotateRight32(x, k);
        }
        {
          x = RotateRight32(x, k);
        }
        {
          x = RotateRight32(x, k);
        }
        {
          x = RotateRight32(x, k);
        }
        {
          x = RotateRight32(x, k);
        }
        {
          x = RotateRight32(x, k);
        }
      }
      return x;
    }
  }

#if NATIVE
  private static ulong K_PopCount_u32_native(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      uint k = (uint)key;
      for (int i = 0; i < n; i++) {
        {
          x = (uint)(global::System.Numerics.BitOperations.PopCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.PopCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.PopCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.PopCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.PopCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.PopCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.PopCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.PopCount(x)) ^ k;
        }
      }
      return x;
    }
  }
#endif
  private static ulong K_PopCount_u32_sequence(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      uint k = (uint)key;
      for (int i = 0; i < n; i++) {
        {
          uint value = x;
          value = value - ((value >> 1) & 1431655765u);
          value = (value & 858993459u) + ((value >> 2) & 858993459u);
          value = (value + (value >> 4)) & 252645135u;
          x = (uint)((int)((value * 16843009u) >> 24)) ^ k;
        }
        {
          uint value = x;
          value = value - ((value >> 1) & 1431655765u);
          value = (value & 858993459u) + ((value >> 2) & 858993459u);
          value = (value + (value >> 4)) & 252645135u;
          x = (uint)((int)((value * 16843009u) >> 24)) ^ k;
        }
        {
          uint value = x;
          value = value - ((value >> 1) & 1431655765u);
          value = (value & 858993459u) + ((value >> 2) & 858993459u);
          value = (value + (value >> 4)) & 252645135u;
          x = (uint)((int)((value * 16843009u) >> 24)) ^ k;
        }
        {
          uint value = x;
          value = value - ((value >> 1) & 1431655765u);
          value = (value & 858993459u) + ((value >> 2) & 858993459u);
          value = (value + (value >> 4)) & 252645135u;
          x = (uint)((int)((value * 16843009u) >> 24)) ^ k;
        }
        {
          uint value = x;
          value = value - ((value >> 1) & 1431655765u);
          value = (value & 858993459u) + ((value >> 2) & 858993459u);
          value = (value + (value >> 4)) & 252645135u;
          x = (uint)((int)((value * 16843009u) >> 24)) ^ k;
        }
        {
          uint value = x;
          value = value - ((value >> 1) & 1431655765u);
          value = (value & 858993459u) + ((value >> 2) & 858993459u);
          value = (value + (value >> 4)) & 252645135u;
          x = (uint)((int)((value * 16843009u) >> 24)) ^ k;
        }
        {
          uint value = x;
          value = value - ((value >> 1) & 1431655765u);
          value = (value & 858993459u) + ((value >> 2) & 858993459u);
          value = (value + (value >> 4)) & 252645135u;
          x = (uint)((int)((value * 16843009u) >> 24)) ^ k;
        }
        {
          uint value = x;
          value = value - ((value >> 1) & 1431655765u);
          value = (value & 858993459u) + ((value >> 2) & 858993459u);
          value = (value + (value >> 4)) & 252645135u;
          x = (uint)((int)((value * 16843009u) >> 24)) ^ k;
        }
      }
      return x;
    }
  }

  private static ulong K_PopCount_u32_helper(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      uint k = (uint)key;
      for (int i = 0; i < n; i++) {
        {
          x = (uint)(PopCount32(x)) ^ k;
        }
        {
          x = (uint)(PopCount32(x)) ^ k;
        }
        {
          x = (uint)(PopCount32(x)) ^ k;
        }
        {
          x = (uint)(PopCount32(x)) ^ k;
        }
        {
          x = (uint)(PopCount32(x)) ^ k;
        }
        {
          x = (uint)(PopCount32(x)) ^ k;
        }
        {
          x = (uint)(PopCount32(x)) ^ k;
        }
        {
          x = (uint)(PopCount32(x)) ^ k;
        }
      }
      return x;
    }
  }

#if NATIVE
  private static ulong K_LeadingZeroCount_u32_native(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      uint k = (uint)key;
      for (int i = 0; i < n; i++) {
        {
          x = (uint)(global::System.Numerics.BitOperations.LeadingZeroCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.LeadingZeroCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.LeadingZeroCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.LeadingZeroCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.LeadingZeroCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.LeadingZeroCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.LeadingZeroCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.LeadingZeroCount(x)) ^ k;
        }
      }
      return x;
    }
  }
#endif
  private static ulong K_LeadingZeroCount_u32_sequence(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      uint k = (uint)key;
      for (int i = 0; i < n; i++) {
        {
          int leadingZeroCount32;
          uint value = x;
          if (value == 0u) {
            leadingZeroCount32 = 32;
          } else {
            int count = 0;
            if (value <= 65535u) {
              count = 16;
              value = value << 16;
            }
            if (value <= 16777215u) {
              count = count + 8;
              value = value << 8;
            }
            if (value <= 268435455u) {
              count = count + 4;
              value = value << 4;
            }
            if (value <= 1073741823u) {
              count = count + 2;
              value = value << 2;
            }
            leadingZeroCount32 = (value <= 2147483647u) ? (count + 1) : count;
          }
          x = (uint)(leadingZeroCount32) ^ k;
        }
        {
          int leadingZeroCount32;
          uint value = x;
          if (value == 0u) {
            leadingZeroCount32 = 32;
          } else {
            int count = 0;
            if (value <= 65535u) {
              count = 16;
              value = value << 16;
            }
            if (value <= 16777215u) {
              count = count + 8;
              value = value << 8;
            }
            if (value <= 268435455u) {
              count = count + 4;
              value = value << 4;
            }
            if (value <= 1073741823u) {
              count = count + 2;
              value = value << 2;
            }
            leadingZeroCount32 = (value <= 2147483647u) ? (count + 1) : count;
          }
          x = (uint)(leadingZeroCount32) ^ k;
        }
        {
          int leadingZeroCount32;
          uint value = x;
          if (value == 0u) {
            leadingZeroCount32 = 32;
          } else {
            int count = 0;
            if (value <= 65535u) {
              count = 16;
              value = value << 16;
            }
            if (value <= 16777215u) {
              count = count + 8;
              value = value << 8;
            }
            if (value <= 268435455u) {
              count = count + 4;
              value = value << 4;
            }
            if (value <= 1073741823u) {
              count = count + 2;
              value = value << 2;
            }
            leadingZeroCount32 = (value <= 2147483647u) ? (count + 1) : count;
          }
          x = (uint)(leadingZeroCount32) ^ k;
        }
        {
          int leadingZeroCount32;
          uint value = x;
          if (value == 0u) {
            leadingZeroCount32 = 32;
          } else {
            int count = 0;
            if (value <= 65535u) {
              count = 16;
              value = value << 16;
            }
            if (value <= 16777215u) {
              count = count + 8;
              value = value << 8;
            }
            if (value <= 268435455u) {
              count = count + 4;
              value = value << 4;
            }
            if (value <= 1073741823u) {
              count = count + 2;
              value = value << 2;
            }
            leadingZeroCount32 = (value <= 2147483647u) ? (count + 1) : count;
          }
          x = (uint)(leadingZeroCount32) ^ k;
        }
        {
          int leadingZeroCount32;
          uint value = x;
          if (value == 0u) {
            leadingZeroCount32 = 32;
          } else {
            int count = 0;
            if (value <= 65535u) {
              count = 16;
              value = value << 16;
            }
            if (value <= 16777215u) {
              count = count + 8;
              value = value << 8;
            }
            if (value <= 268435455u) {
              count = count + 4;
              value = value << 4;
            }
            if (value <= 1073741823u) {
              count = count + 2;
              value = value << 2;
            }
            leadingZeroCount32 = (value <= 2147483647u) ? (count + 1) : count;
          }
          x = (uint)(leadingZeroCount32) ^ k;
        }
        {
          int leadingZeroCount32;
          uint value = x;
          if (value == 0u) {
            leadingZeroCount32 = 32;
          } else {
            int count = 0;
            if (value <= 65535u) {
              count = 16;
              value = value << 16;
            }
            if (value <= 16777215u) {
              count = count + 8;
              value = value << 8;
            }
            if (value <= 268435455u) {
              count = count + 4;
              value = value << 4;
            }
            if (value <= 1073741823u) {
              count = count + 2;
              value = value << 2;
            }
            leadingZeroCount32 = (value <= 2147483647u) ? (count + 1) : count;
          }
          x = (uint)(leadingZeroCount32) ^ k;
        }
        {
          int leadingZeroCount32;
          uint value = x;
          if (value == 0u) {
            leadingZeroCount32 = 32;
          } else {
            int count = 0;
            if (value <= 65535u) {
              count = 16;
              value = value << 16;
            }
            if (value <= 16777215u) {
              count = count + 8;
              value = value << 8;
            }
            if (value <= 268435455u) {
              count = count + 4;
              value = value << 4;
            }
            if (value <= 1073741823u) {
              count = count + 2;
              value = value << 2;
            }
            leadingZeroCount32 = (value <= 2147483647u) ? (count + 1) : count;
          }
          x = (uint)(leadingZeroCount32) ^ k;
        }
        {
          int leadingZeroCount32;
          uint value = x;
          if (value == 0u) {
            leadingZeroCount32 = 32;
          } else {
            int count = 0;
            if (value <= 65535u) {
              count = 16;
              value = value << 16;
            }
            if (value <= 16777215u) {
              count = count + 8;
              value = value << 8;
            }
            if (value <= 268435455u) {
              count = count + 4;
              value = value << 4;
            }
            if (value <= 1073741823u) {
              count = count + 2;
              value = value << 2;
            }
            leadingZeroCount32 = (value <= 2147483647u) ? (count + 1) : count;
          }
          x = (uint)(leadingZeroCount32) ^ k;
        }
      }
      return x;
    }
  }

  private static ulong K_LeadingZeroCount_u32_helper(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      uint k = (uint)key;
      for (int i = 0; i < n; i++) {
        {
          x = (uint)(LeadingZeroCount32(x)) ^ k;
        }
        {
          x = (uint)(LeadingZeroCount32(x)) ^ k;
        }
        {
          x = (uint)(LeadingZeroCount32(x)) ^ k;
        }
        {
          x = (uint)(LeadingZeroCount32(x)) ^ k;
        }
        {
          x = (uint)(LeadingZeroCount32(x)) ^ k;
        }
        {
          x = (uint)(LeadingZeroCount32(x)) ^ k;
        }
        {
          x = (uint)(LeadingZeroCount32(x)) ^ k;
        }
        {
          x = (uint)(LeadingZeroCount32(x)) ^ k;
        }
      }
      return x;
    }
  }

#if NATIVE
  private static ulong K_TrailingZeroCount_u32_native(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      uint k = (uint)key;
      for (int i = 0; i < n; i++) {
        {
          x = (uint)(global::System.Numerics.BitOperations.TrailingZeroCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.TrailingZeroCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.TrailingZeroCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.TrailingZeroCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.TrailingZeroCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.TrailingZeroCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.TrailingZeroCount(x)) ^ k;
        }
        {
          x = (uint)(global::System.Numerics.BitOperations.TrailingZeroCount(x)) ^ k;
        }
      }
      return x;
    }
  }
#endif
  private static ulong K_TrailingZeroCount_u32_sequence(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      uint k = (uint)key;
      for (int i = 0; i < n; i++) {
        {
          int trailingZeroCount32;
          uint value = x;
          if (value == 0u) {
            trailingZeroCount32 = 32;
          } else {
            int count = 0;
            if ((value & 65535u) == 0u) {
              count = 16;
              value = value >> 16;
            }
            if ((value & 255u) == 0u) {
              count = count + 8;
              value = value >> 8;
            }
            if ((value & 15u) == 0u) {
              count = count + 4;
              value = value >> 4;
            }
            if ((value & 3u) == 0u) {
              count = count + 2;
              value = value >> 2;
            }
            trailingZeroCount32 = ((value & 1u) == 0u) ? (count + 1) : count;
          }
          x = (uint)(trailingZeroCount32) ^ k;
        }
        {
          int trailingZeroCount32;
          uint value = x;
          if (value == 0u) {
            trailingZeroCount32 = 32;
          } else {
            int count = 0;
            if ((value & 65535u) == 0u) {
              count = 16;
              value = value >> 16;
            }
            if ((value & 255u) == 0u) {
              count = count + 8;
              value = value >> 8;
            }
            if ((value & 15u) == 0u) {
              count = count + 4;
              value = value >> 4;
            }
            if ((value & 3u) == 0u) {
              count = count + 2;
              value = value >> 2;
            }
            trailingZeroCount32 = ((value & 1u) == 0u) ? (count + 1) : count;
          }
          x = (uint)(trailingZeroCount32) ^ k;
        }
        {
          int trailingZeroCount32;
          uint value = x;
          if (value == 0u) {
            trailingZeroCount32 = 32;
          } else {
            int count = 0;
            if ((value & 65535u) == 0u) {
              count = 16;
              value = value >> 16;
            }
            if ((value & 255u) == 0u) {
              count = count + 8;
              value = value >> 8;
            }
            if ((value & 15u) == 0u) {
              count = count + 4;
              value = value >> 4;
            }
            if ((value & 3u) == 0u) {
              count = count + 2;
              value = value >> 2;
            }
            trailingZeroCount32 = ((value & 1u) == 0u) ? (count + 1) : count;
          }
          x = (uint)(trailingZeroCount32) ^ k;
        }
        {
          int trailingZeroCount32;
          uint value = x;
          if (value == 0u) {
            trailingZeroCount32 = 32;
          } else {
            int count = 0;
            if ((value & 65535u) == 0u) {
              count = 16;
              value = value >> 16;
            }
            if ((value & 255u) == 0u) {
              count = count + 8;
              value = value >> 8;
            }
            if ((value & 15u) == 0u) {
              count = count + 4;
              value = value >> 4;
            }
            if ((value & 3u) == 0u) {
              count = count + 2;
              value = value >> 2;
            }
            trailingZeroCount32 = ((value & 1u) == 0u) ? (count + 1) : count;
          }
          x = (uint)(trailingZeroCount32) ^ k;
        }
        {
          int trailingZeroCount32;
          uint value = x;
          if (value == 0u) {
            trailingZeroCount32 = 32;
          } else {
            int count = 0;
            if ((value & 65535u) == 0u) {
              count = 16;
              value = value >> 16;
            }
            if ((value & 255u) == 0u) {
              count = count + 8;
              value = value >> 8;
            }
            if ((value & 15u) == 0u) {
              count = count + 4;
              value = value >> 4;
            }
            if ((value & 3u) == 0u) {
              count = count + 2;
              value = value >> 2;
            }
            trailingZeroCount32 = ((value & 1u) == 0u) ? (count + 1) : count;
          }
          x = (uint)(trailingZeroCount32) ^ k;
        }
        {
          int trailingZeroCount32;
          uint value = x;
          if (value == 0u) {
            trailingZeroCount32 = 32;
          } else {
            int count = 0;
            if ((value & 65535u) == 0u) {
              count = 16;
              value = value >> 16;
            }
            if ((value & 255u) == 0u) {
              count = count + 8;
              value = value >> 8;
            }
            if ((value & 15u) == 0u) {
              count = count + 4;
              value = value >> 4;
            }
            if ((value & 3u) == 0u) {
              count = count + 2;
              value = value >> 2;
            }
            trailingZeroCount32 = ((value & 1u) == 0u) ? (count + 1) : count;
          }
          x = (uint)(trailingZeroCount32) ^ k;
        }
        {
          int trailingZeroCount32;
          uint value = x;
          if (value == 0u) {
            trailingZeroCount32 = 32;
          } else {
            int count = 0;
            if ((value & 65535u) == 0u) {
              count = 16;
              value = value >> 16;
            }
            if ((value & 255u) == 0u) {
              count = count + 8;
              value = value >> 8;
            }
            if ((value & 15u) == 0u) {
              count = count + 4;
              value = value >> 4;
            }
            if ((value & 3u) == 0u) {
              count = count + 2;
              value = value >> 2;
            }
            trailingZeroCount32 = ((value & 1u) == 0u) ? (count + 1) : count;
          }
          x = (uint)(trailingZeroCount32) ^ k;
        }
        {
          int trailingZeroCount32;
          uint value = x;
          if (value == 0u) {
            trailingZeroCount32 = 32;
          } else {
            int count = 0;
            if ((value & 65535u) == 0u) {
              count = 16;
              value = value >> 16;
            }
            if ((value & 255u) == 0u) {
              count = count + 8;
              value = value >> 8;
            }
            if ((value & 15u) == 0u) {
              count = count + 4;
              value = value >> 4;
            }
            if ((value & 3u) == 0u) {
              count = count + 2;
              value = value >> 2;
            }
            trailingZeroCount32 = ((value & 1u) == 0u) ? (count + 1) : count;
          }
          x = (uint)(trailingZeroCount32) ^ k;
        }
      }
      return x;
    }
  }

  private static ulong K_TrailingZeroCount_u32_helper(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      uint k = (uint)key;
      for (int i = 0; i < n; i++) {
        {
          x = (uint)(TrailingZeroCount32(x)) ^ k;
        }
        {
          x = (uint)(TrailingZeroCount32(x)) ^ k;
        }
        {
          x = (uint)(TrailingZeroCount32(x)) ^ k;
        }
        {
          x = (uint)(TrailingZeroCount32(x)) ^ k;
        }
        {
          x = (uint)(TrailingZeroCount32(x)) ^ k;
        }
        {
          x = (uint)(TrailingZeroCount32(x)) ^ k;
        }
        {
          x = (uint)(TrailingZeroCount32(x)) ^ k;
        }
        {
          x = (uint)(TrailingZeroCount32(x)) ^ k;
        }
      }
      return x;
    }
  }

#if NATIVE
  private static ulong K_ByteSwap_u32_native(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      uint k = (uint)key;
      for (int i = 0; i < n; i++) {
        {
          x = (uint)(global::System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(x)) ^ k;
        }
        {
          x = (uint)(global::System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(x)) ^ k;
        }
        {
          x = (uint)(global::System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(x)) ^ k;
        }
        {
          x = (uint)(global::System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(x)) ^ k;
        }
        {
          x = (uint)(global::System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(x)) ^ k;
        }
        {
          x = (uint)(global::System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(x)) ^ k;
        }
        {
          x = (uint)(global::System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(x)) ^ k;
        }
        {
          x = (uint)(global::System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(x)) ^ k;
        }
      }
      return x;
    }
  }
#endif
  private static ulong K_ByteSwap_u32_sequence(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      uint k = (uint)key;
      for (int i = 0; i < n; i++) {
        {
          x = (uint)((((x << 24) | ((x & 65280u) << 8)) | ((x >> 8) & 65280u)) | (x >> 24)) ^ k;
        }
        {
          x = (uint)((((x << 24) | ((x & 65280u) << 8)) | ((x >> 8) & 65280u)) | (x >> 24)) ^ k;
        }
        {
          x = (uint)((((x << 24) | ((x & 65280u) << 8)) | ((x >> 8) & 65280u)) | (x >> 24)) ^ k;
        }
        {
          x = (uint)((((x << 24) | ((x & 65280u) << 8)) | ((x >> 8) & 65280u)) | (x >> 24)) ^ k;
        }
        {
          x = (uint)((((x << 24) | ((x & 65280u) << 8)) | ((x >> 8) & 65280u)) | (x >> 24)) ^ k;
        }
        {
          x = (uint)((((x << 24) | ((x & 65280u) << 8)) | ((x >> 8) & 65280u)) | (x >> 24)) ^ k;
        }
        {
          x = (uint)((((x << 24) | ((x & 65280u) << 8)) | ((x >> 8) & 65280u)) | (x >> 24)) ^ k;
        }
        {
          x = (uint)((((x << 24) | ((x & 65280u) << 8)) | ((x >> 8) & 65280u)) | (x >> 24)) ^ k;
        }
      }
      return x;
    }
  }

  private static ulong K_ByteSwap_u32_helper(int n, ulong seed, ulong key) {
    unchecked {
      uint x = (uint)seed;
      uint k = (uint)key;
      for (int i = 0; i < n; i++) {
        {
          x = (uint)(ByteSwap32(x)) ^ k;
        }
        {
          x = (uint)(ByteSwap32(x)) ^ k;
        }
        {
          x = (uint)(ByteSwap32(x)) ^ k;
        }
        {
          x = (uint)(ByteSwap32(x)) ^ k;
        }
        {
          x = (uint)(ByteSwap32(x)) ^ k;
        }
        {
          x = (uint)(ByteSwap32(x)) ^ k;
        }
        {
          x = (uint)(ByteSwap32(x)) ^ k;
        }
        {
          x = (uint)(ByteSwap32(x)) ^ k;
        }
      }
      return x;
    }
  }

}