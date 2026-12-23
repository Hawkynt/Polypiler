import com.sun.source.util.JavacTask;
import java.nio.charset.StandardCharsets;
import java.nio.file.Path;
import java.util.List;
import java.util.Locale;
import javax.tools.Diagnostic;
import javax.tools.DiagnosticCollector;
import javax.tools.JavaCompiler;
import javax.tools.JavaFileObject;
import javax.tools.StandardJavaFileManager;
import javax.tools.ToolProvider;

/**
 * The syntax-phase verdict of javac on each file: JavacTask.parse() alone, so no diagnostic of
 * entering, attribution or flow analysis is reported. Prints one line per file:
 * "name accepted" or "name refused line:column key", the first error by position.
 * Run as: java JavacSyntax.java <release> <file>...
 */
public final class JavacSyntax {

  public static void main(String[] args) throws Exception {
    JavaCompiler compiler = ToolProvider.getSystemJavaCompiler();
    for (int index = 1; index < args.length; ++index) {
      DiagnosticCollector<JavaFileObject> collector = new DiagnosticCollector<>();
      try (StandardJavaFileManager files = compiler.getStandardFileManager(collector, Locale.ROOT, StandardCharsets.UTF_8)) {
        JavacTask task = (JavacTask) compiler.getTask(null, files, collector, List.of("--release", args[0], "-proc:none"), null,
          files.getJavaFileObjects(Path.of(args[index])));
        task.parse();
      }

      Diagnostic<? extends JavaFileObject> first = null;
      for (Diagnostic<? extends JavaFileObject> diagnostic : collector.getDiagnostics())
        if (diagnostic.getKind() == Diagnostic.Kind.ERROR && (first == null || diagnostic.getPosition() < first.getPosition()))
          first = diagnostic;

      String name = Path.of(args[index]).getFileName().toString();
      System.out.println(first == null ? name + " accepted"
        : name + " refused " + first.getLineNumber() + ":" + first.getColumnNumber() + " " + first.getCode());
    }
  }
}
