<?php

declare(strict_types=1);

namespace Sample\Tests;

use PHPUnit\Framework\TestCase;
use Sample\Calc;

final class CalcTest extends TestCase {

  public function testAdd(): void {
    self::assertSame(5, Calc::add(2, 3));
  }

  public function testWrong(): void {
    self::assertSame(6, Calc::add(2, 3));
  }

}
