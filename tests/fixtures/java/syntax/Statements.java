// Statements: every statement form, both switch forms, labels, try with resources, local declarations.
import java.io.*;
import java.util.*;

class Statements {
  int run(int n, List<String> items) throws Exception {
    int total = 0;
    var local = 1;
    final int fixed = 2;
    int i, j = 0, k[] = {1};
    ;
    if (n > 0) total++;
    if (n > 1) { total += 2; } else if (n < -1) total--; else { }
    while (n-- > 0) total++;
    do { total--; } while (total > 100);
    for (i = 0, j = 1; i < n; i++, j--) continue;
    for (int p = 0, q = 0; p < q; ) break;
    for (;;) break;
    for (String item : items) total += item.length();
    for (final var item : items) { }
    outer:
    for (int p = 0; p < 3; p++) {
      inner:
      while (true) {
        if (p == 1) continue outer;
        break inner;
      }
    }
    labelled: { break labelled; }
    switch (n) {
      case 0:
        total = 0;
        break;
      case 1:
      case 2: {
        total = 1;
      }
      default:
        total = 2;
    }
    switch (n) {
      case 0 -> total = 0;
      case 1, 2 -> { total = 1; }
      default -> throw new IllegalArgumentException();
    }
    switch (n) { }
    try {
      total /= n;
    } catch (ArithmeticException | IllegalStateException e) {
      total = -1;
    } catch (final RuntimeException e) {
      throw e;
    } finally {
      total++;
    }
    try (InputStream in = new ByteArrayInputStream(new byte[0]); var out = new ByteArrayOutputStream()) {
      in.read();
    }
    InputStream shared = new ByteArrayInputStream(new byte[0]);
    try (shared; Statements.this.resource) { }
    try { } finally { }
    synchronized (this) { total++; }
    assert total > 0;
    assert total > 0 : "positive " + total;
    class Local { int v; }
    record Pair(int a, int b) { }
    enum Color { RED, GREEN }
    interface Visitor { void visit(); }
    abstract class Base { }
    final class Leaf extends Base { }
    new Local().v = 3;
    int yield = 5;
    yield++;
    int record = 1, var = 2, sealed = 3, permits = 4;
    if (n == 0) return yield;
    throw new Exception("end " + record + var + sealed + permits);
  }

  InputStream resource;
}
