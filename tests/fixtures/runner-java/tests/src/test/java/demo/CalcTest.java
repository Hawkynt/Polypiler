package demo;

import static org.junit.jupiter.api.Assertions.assertEquals;

import org.junit.jupiter.api.DisplayName;
import org.junit.jupiter.api.Test;

/** Two tests that pass and one that fails on purpose. */
class CalcTest {

  @Test
  @DisplayName("adds small numbers")
  void addsSmallNumbers() {
    assertEquals(5, Calc.add(2, 3));
  }

  @Test
  @DisplayName("wraps around on overflow")
  void wraps() {
    assertEquals(Integer.MIN_VALUE, Calc.add(Integer.MAX_VALUE, 1));
  }

  @Test
  @DisplayName("fails on purpose")
  void failsOnPurpose() {
    assertEquals(4, Calc.add(2, 3), "two and three");
  }

}
