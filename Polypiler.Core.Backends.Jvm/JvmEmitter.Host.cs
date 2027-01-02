using Polypiler.Core.Backends.Jvm.Bytecode;
using Polypiler.Core.Backends.Jvm.ClassFile;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <content>
/// The host operations of the process, the clock and random numbers (#2937, ADR 0010): members of the class library
/// of Java 8 where one call is the operation, else a static helper of the module's class, written only where it is called.
/// </content>
public static partial class JvmEmitter {

  private const string SystemClass = "java/lang/System";

  private const string HostTextClass = "java/lang/String";

  private const string HostPrintDescriptor = "(Ljava/io/PrintStream;Ljava/lang/String;)V";

  private const string HostTextToTextDescriptor = "(Ljava/lang/String;)Ljava/lang/String;";

  private const long NanosecondsPerMillisecond = 1_000_000;

  private const long NanosecondsPerSecond = 1_000_000_000;

  /// <summary>Whether the backend writes a host operation; it has none yet for the files, the arguments and the zone's type record.</summary>
  private static bool IsSupportedHostOperation(IrHostOp op) => op is IrHostOp.WriteOutput or IrHostOp.WriteError or IrHostOp.Exit
    or IrHostOp.Environment or IrHostOp.Platform or IrHostOp.Random or IrHostOp.SecureRandomBytes
    or IrHostOp.WallClock or IrHostOp.LocalOffset or IrHostOp.MonotonicClock or IrHostOp.Sleep;

  private sealed partial class ModuleEmitter {

    /// <summary>The type of a reference for the verifier.</summary>
    private VType HostReference(string internalName) => VType.Object(this._pool.AddClass(internalName));

    private void AddHostHelper(string name, string descriptor, JvmCodeBuilder code)
      => this._moduleHelpers.Add(new JvmMethodDef(ClassFileWriter.AccStatic, name, descriptor, code.Build()));

    /// <summary>Writes a string to a stream; a null string writes nothing, where <c>print</c> writes "null".</summary>
    private string EnsureHostPrintHelper() {
      const string name = "$hostPrint";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      var (stream, text) = (this.HostReference("java/io/PrintStream"), this.HostReference(HostTextClass));
      var code = new JvmCodeBuilder(this._pool, [stream, text]);
      var done = code.DefineLabel();
      code.EmitLoad(1, text);
      code.EmitBranch(JvmOpcode.Ifnull, done);
      code.EmitLoad(0, stream);
      code.EmitLoad(1, text);
      code.EmitInvoke(JvmOpcode.Invokevirtual, "java/io/PrintStream", "print", "(Ljava/lang/String;)V", 1);
      code.MarkLabel(done);
      code.EmitReturn(JvmOpcode.Return);
      this.AddHostHelper(name, HostPrintDescriptor, code);
      return name;
    }

    /// <summary>
    /// A string printed to a stream of a byte per character (#3977), nothing for null; a character above 255 is an
    /// <c>IllegalArgumentException</c>, where <c>getBytes</c> alone would write a question mark.
    /// </summary>
    private string EnsureHostPrintBytesHelper() {
      const string name = "$hostPrintBytes", charsetClass = "java/nio/charset/Charset", streamClass = "java/io/PrintStream";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      var (stream, text) = (this.HostReference(streamClass), this.HostReference(HostTextClass));
      var (charset, bytes) = (this.HostReference(charsetClass), this.HostReference("[B"));
      var code = new JvmCodeBuilder(this._pool, [stream, text]);
      var (latin, written) = (code.AllocateLocal(charset), code.AllocateLocal(bytes));
      var (some, narrow) = (code.DefineLabel(), code.DefineLabel());
      code.EmitLoad(1, text);
      code.EmitBranch(JvmOpcode.Ifnonnull, some);
      code.EmitReturn(JvmOpcode.Return);
      code.MarkLabel(some);
      code.EmitConstString("ISO-8859-1");
      code.EmitInvoke(JvmOpcode.Invokestatic, charsetClass, "forName", "(Ljava/lang/String;)Ljava/nio/charset/Charset;", 1, charset);
      code.EmitStore(latin, charset);
      code.EmitLoad(latin, charset);
      code.EmitInvoke(JvmOpcode.Invokevirtual, charsetClass, "newEncoder", "()Ljava/nio/charset/CharsetEncoder;", 0, this.HostReference("java/nio/charset/CharsetEncoder"));
      code.EmitLoad(1, text);
      code.EmitInvoke(JvmOpcode.Invokevirtual, "java/nio/charset/CharsetEncoder", "canEncode", "(Ljava/lang/CharSequence;)Z", 1, VType.Int);
      code.EmitBranch(JvmOpcode.Ifne, narrow);
      const string refused = "java/lang/IllegalArgumentException";
      code.EmitNew(refused);
      code.EmitDup();
      code.EmitConstString("codec can't encode a character above 255");
      code.EmitInvoke(JvmOpcode.Invokespecial, refused, "<init>", "(Ljava/lang/String;)V", 1);
      code.EmitAthrow();
      code.MarkLabel(narrow);
      code.EmitLoad(1, text);
      code.EmitLoad(latin, charset);
      code.EmitInvoke(JvmOpcode.Invokevirtual, HostTextClass, "getBytes", "(Ljava/nio/charset/Charset;)[B", 1, bytes);
      code.EmitStore(written, bytes);
      code.EmitLoad(0, stream);
      code.EmitLoad(written, bytes);
      code.EmitConstInt(0);
      code.EmitLoad(written, bytes);
      code.EmitOp(JvmOpcode.Arraylength, 1, VType.Int);
      code.EmitInvoke(JvmOpcode.Invokevirtual, streamClass, "write", "([BII)V", 3);
      code.EmitLoad(0, stream);
      code.EmitInvoke(JvmOpcode.Invokevirtual, streamClass, "flush", "()V", 0);
      code.EmitReturn(JvmOpcode.Return);
      this.AddHostHelper(name, HostPrintDescriptor, code);
      return name;
    }

    /// <summary>An environment variable; that of a null name is null, where <c>getenv</c> throws.</summary>
    private string EnsureHostEnvironmentHelper() {
      const string name = "$hostEnv";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      var text = this.HostReference(HostTextClass);
      var code = new JvmCodeBuilder(this._pool, [text]);
      var named = code.DefineLabel();
      code.EmitLoad(0, text);
      code.EmitBranch(JvmOpcode.Ifnonnull, named);
      code.EmitNull();
      code.EmitReturn(JvmOpcode.Areturn);
      code.MarkLabel(named);
      code.EmitLoad(0, text);
      code.EmitInvoke(JvmOpcode.Invokestatic, SystemClass, "getenv", HostTextToTextDescriptor, 1, text);
      code.EmitReturn(JvmOpcode.Areturn);
      this.AddHostHelper(name, HostTextToTextDescriptor, code);
      return name;
    }

    /// <summary>The platform by the start of the property <c>os.name</c>.</summary>
    private string EnsureHostPlatformHelper() {
      const string name = "$hostPlatform";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      var text = this.HostReference(HostTextClass);
      var code = new JvmCodeBuilder(this._pool, []);
      var system = code.AllocateLocal(text);
      code.EmitConstString("os.name");
      code.EmitInvoke(JvmOpcode.Invokestatic, SystemClass, "getProperty", HostTextToTextDescriptor, 1, text);
      code.EmitStore(system, text);
      foreach (var (start, platform) in new[] { ("Linux", "linux"), ("Windows", "windows"), ("Mac", "darwin") }) {
        var next = code.DefineLabel();
        code.EmitLoad(system, text);
        code.EmitConstString(start);
        code.EmitInvoke(JvmOpcode.Invokevirtual, HostTextClass, "startsWith", "(Ljava/lang/String;)Z", 1, VType.Int);
        code.EmitBranch(JvmOpcode.Ifeq, next);
        code.EmitConstString(platform);
        code.EmitReturn(JvmOpcode.Areturn);
        code.MarkLabel(next);
      }

      code.EmitConstString("other");
      code.EmitReturn(JvmOpcode.Areturn);
      this.AddHostHelper(name, "()Ljava/lang/String;", code);
      return name;
    }

    /// <summary>A new array of secure random bytes; a negative count is the integer overflow of the IR.</summary>
    private string EnsureHostSecureHelper() {
      const string name = "$hostSecure";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      const string source = "java/security/SecureRandom";
      var bytes = this.HostReference("[B");
      var code = new JvmCodeBuilder(this._pool, [VType.Int]);
      var made = code.AllocateLocal(bytes);
      var counted = code.DefineLabel();
      code.EmitLoad(0, VType.Int);
      code.EmitBranch(JvmOpcode.Ifge, counted);
      this.Throw(code, IrExceptionClass.OverflowException, "Array length must not be negative.");
      code.MarkLabel(counted);
      code.EmitLoad(0, VType.Int);
      this.EmitArrayAlloc(code, IrType.U8, "[B");
      code.EmitStore(made, bytes);
      code.EmitNew(source);
      code.EmitDup();
      code.EmitInvoke(JvmOpcode.Invokespecial, source, "<init>", "()V", 0);
      code.EmitLoad(made, bytes);
      code.EmitInvoke(JvmOpcode.Invokevirtual, source, "nextBytes", "([B)V", 1);
      code.EmitLoad(made, bytes);
      code.EmitReturn(JvmOpcode.Areturn);
      this.AddHostHelper(name, "(I)[B", code);
      return name;
    }

    /// <summary>The nanoseconds since 1970 of <c>Instant.now()</c>, which is finer than <c>currentTimeMillis</c> from Java 9 on.</summary>
    private string EnsureHostWallClockHelper() {
      const string name = "$hostWallClock";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      const string instant = "java/time/Instant";
      var now = this.HostReference(instant);
      var code = new JvmCodeBuilder(this._pool, []);
      var read = code.AllocateLocal(now);
      code.EmitInvoke(JvmOpcode.Invokestatic, instant, "now", "()Ljava/time/Instant;", 0, now);
      code.EmitStore(read, now);
      code.EmitLoad(read, now);
      code.EmitInvoke(JvmOpcode.Invokevirtual, instant, "getEpochSecond", "()J", 0, VType.Long);
      code.EmitConstLong(NanosecondsPerSecond);
      code.EmitOp(JvmOpcode.Lmul, 2, VType.Long);
      code.EmitLoad(read, now);
      code.EmitInvoke(JvmOpcode.Invokevirtual, instant, "getNano", "()I", 0, VType.Int);
      code.EmitOp(JvmOpcode.I2l, 1, VType.Long);
      code.EmitOp(JvmOpcode.Ladd, 2, VType.Long);
      code.EmitReturn(JvmOpcode.Lreturn);
      this.AddHostHelper(name, "()J", code);
      return name;
    }

    /// <summary>
    /// Sleeps the milliseconds that hold the nanoseconds, <c>(count - 1) / 1000000 + 1</c>, none for a count below 1:
    /// <c>Thread.sleep</c> of milliseconds and nanoseconds rounds to the nearest millisecond on Java 8.
    /// </summary>
    private string EnsureHostSleepHelper() {
      const string name = "$hostSleep";
      if (!this._helperNames.TryAdd(name, name))
        return name;

      var code = new JvmCodeBuilder(this._pool, [VType.Long]);
      var done = code.DefineLabel();
      code.EmitLoad(0, VType.Long);
      code.EmitConstLong(0);
      code.EmitOp(JvmOpcode.Lcmp, 2, VType.Int);
      code.EmitBranch(JvmOpcode.Ifle, done);
      code.EmitLoad(0, VType.Long);
      code.EmitConstLong(1);
      code.EmitOp(JvmOpcode.Lsub, 2, VType.Long);
      code.EmitConstLong(NanosecondsPerMillisecond);
      code.EmitOp(JvmOpcode.Ldiv, 2, VType.Long);
      code.EmitConstLong(1);
      code.EmitOp(JvmOpcode.Ladd, 2, VType.Long);
      code.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/Thread", "sleep", "(J)V", 1);
      code.MarkLabel(done);
      code.EmitReturn(JvmOpcode.Return);
      this.AddHostHelper(name, "(J)V", code);
      return name;
    }

    private sealed partial class MethodContext {

      /// <summary>The type of a reference in the constant pool of the class this method is of: a lambda and a declared class have their own.</summary>
      private VType HostReference(string internalName) => VType.Object(this.Pool.AddClass(internalName));

      private void EmitHostHelper(string helper, string descriptor, int arguments, VType? result = null)
        => this.Code.EmitInvoke(JvmOpcode.Invokestatic, this._owner._internalClassName, helper, descriptor, arguments, result);

      /// <summary>Emits a host operation that <see cref="IsSupportedHostOperation"/> let through.</summary>
      private void EmitHost(IrHost operation) {
        var text = this.HostReference(HostTextClass);
        if (operation.Op is IrHostOp.WriteOutput or IrHostOp.WriteError)
          this.Code.EmitStaticField(JvmOpcode.Getstatic, SystemClass, operation.Op == IrHostOp.WriteOutput ? "out" : "err", "Ljava/io/PrintStream;", this.HostReference("java/io/PrintStream"));

        foreach (var argument in operation.Arguments)
          this.EmitExpr(argument);

        // A constant is never null, so that it needs no check.
        var isConstant = operation.Arguments is [IrStrConst];
        switch (operation.Op) {
          case IrHostOp.WriteOutput or IrHostOp.WriteError when this._owner._module.StandardStreams == IrTextEncoding.Latin1:
            this.EmitHostHelper(this._owner.EnsureHostPrintBytesHelper(), HostPrintDescriptor, 2);
            break;
          case IrHostOp.WriteOutput or IrHostOp.WriteError when isConstant:
            this.Code.EmitInvoke(JvmOpcode.Invokevirtual, "java/io/PrintStream", "print", "(Ljava/lang/String;)V", 1);
            break;
          case IrHostOp.WriteOutput or IrHostOp.WriteError:
            this.EmitHostHelper(this._owner.EnsureHostPrintHelper(), HostPrintDescriptor, 2);
            break;
          case IrHostOp.Exit:
            this.Code.EmitInvoke(JvmOpcode.Invokestatic, SystemClass, "exit", "(I)V", 1);
            break;
          case IrHostOp.Environment when isConstant:
            this.Code.EmitInvoke(JvmOpcode.Invokestatic, SystemClass, "getenv", HostTextToTextDescriptor, 1, text);
            break;
          case IrHostOp.Environment:
            this.EmitHostHelper(this._owner.EnsureHostEnvironmentHelper(), HostTextToTextDescriptor, 1, text);
            break;
          case IrHostOp.Platform:
            this.EmitHostHelper(this._owner.EnsureHostPlatformHelper(), "()Ljava/lang/String;", 0, text);
            break;
          case IrHostOp.Random:
            this.Code.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/Math", "random", "()D", 0, VType.Double);
            break;
          case IrHostOp.SecureRandomBytes:
            this.EmitHostHelper(this._owner.EnsureHostSecureHelper(), "(I)[B", 1, this.HostReference("[B"));
            break;
          case IrHostOp.WallClock:
            this.EmitHostHelper(this._owner.EnsureHostWallClockHelper(), "()J", 0, VType.Long);
            break;
          case IrHostOp.LocalOffset:
            this.EmitLocalOffset();
            break;
          case IrHostOp.MonotonicClock:
            this.Code.EmitInvoke(JvmOpcode.Invokestatic, SystemClass, "nanoTime", "()J", 0, VType.Long);
            break;
          default:
            this.EmitHostHelper(this._owner.EnsureHostSleepHelper(), "(J)V", 1);
            break;
        }
      }

      /// <summary>
      /// The seconds east of UTC at the instant on the stack. Its milliseconds are rounded down, so that an instant
      /// before 1970 just before a change of the offset is not taken for the change.
      /// </summary>
      private void EmitLocalOffset() {
        const string zone = "java/util/TimeZone";
        var instant = this.Code.AllocateLocal(VType.Long);
        this.Code.EmitStore(instant, VType.Long);
        this.Code.EmitInvoke(JvmOpcode.Invokestatic, zone, "getDefault", "()Ljava/util/TimeZone;", 0, this.HostReference(zone));
        this.Code.EmitLoad(instant, VType.Long);
        this.Code.EmitConstLong(NanosecondsPerMillisecond);
        this.Code.EmitInvoke(JvmOpcode.Invokestatic, "java/lang/Math", "floorDiv", "(JJ)J", 2, VType.Long);
        this.Code.EmitInvoke(JvmOpcode.Invokevirtual, zone, "getOffset", "(J)I", 1, VType.Int);
        this.Code.EmitConstInt(1000);
        this.Code.EmitOp(JvmOpcode.Idiv, 2, VType.Int);
        this.Code.EmitOp(JvmOpcode.I2l, 1, VType.Long);
      }

    }

  }

}
