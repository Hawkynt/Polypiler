// The Polypiler driver of one PHP function (#727): the value images of the image codec (little-endian,
// counts as u32), decoded into the PHP values of the runner's declaration table and encoded back with
// the exact type each image type takes; one line per call on standard output, the output image in
// lower-case hexadecimal or "!<trap class> <native name>". The input lines come from the file named by
// the first argument. The generator puts the opening tag, POLYPILER_INT_SIZE, POLYPILER_REQUIRES,
// POLYPILER_EXPORT, POLYPILER_SIGNATURE, POLYPILER_TRAPS and the functions polypiler_defined,
// polypiler_reflect and polypiler_call in front of this text. Exit code 96 is a build whose integers
// are not 8 bytes wide, 97 a protocol error, 98 an export that is not defined; a file that fails while
// it loads ends with php's own exit code. Without a signature the driver prints the declarations of the
// function as one JSON line and calls nothing.

if (POLYPILER_INT_SIZE !== 8) {
  fwrite(STDERR, POLYPILER_INT_SIZE . "\n");
  exit(96);
}

final class PolypilerProtocol extends Exception {}

final class PolypilerResultType extends Exception {}

function polypiler_protocol(string $reason): never {
  fwrite(STDERR, POLYPILER_EXPORT . ': ' . $reason . "\n");
  exit(97);
}

// Every warning, notice and deprecation becomes an ErrorException, so that it comes back as a trap
// line instead of vanishing on standard error; what the @ operator silences stays silent.
set_error_handler(static function (int $severity, string $message, string $file, int $line): bool {
  if ((error_reporting() & $severity) === 0)
    return false;

  throw new ErrorException($message, 0, $severity, $file, $line);
});

// ---- reading ----------------------------------------------------------------------------------------

final class PolypilerReader {

  private int $at = 0;

  public function __construct(private readonly string $bytes) {}

  public function rest(): int {
    return strlen($this->bytes) - $this->at;
  }

  public function take(int $count): string {
    if ($this->rest() < $count)
      throw new PolypilerProtocol('the input image ends inside a value');

    $taken = substr($this->bytes, $this->at, $count);
    $this->at += $count;
    return $taken;
  }

  public function count(): int {
    $value = unpack('V', $this->take(4))[1];
    if ($value > $this->rest())
      throw new PolypilerProtocol("a count of $value exceeds the rest of the input image");

    return $value;
  }

  public function value(array $type): mixed {
    switch ($type['k']) {
      case 'int':
        return polypiler_integer($this->take($type['w']), $type['w'], $type['s']);
      case 'float':
        return $type['w'] === 4 ? unpack('g', $this->take(4))[1] : unpack('e', $this->take(8))[1];
      case 'bool':
        $byte = ord($this->take(1));
        if ($byte > 1)
          throw new PolypilerProtocol('a bool is 00 or 01');

        return $byte === 1;
      case 'bytes':
        return $this->take($this->count());
      case 'utf8':
        $text = $this->take($this->count());
        if (preg_match('//u', $text) !== 1)
          throw new PolypilerProtocol('a utf8 value is not well-formed UTF-8');

        return $text;
      case 'seq':
        $list = [];
        for ($count = $this->count(); $count > 0; --$count)
          $list[] = $this->value($type['e']);

        return $list;
      case 'opt':
        $present = ord($this->take(1));
        if ($present > 1)
          throw new PolypilerProtocol('a presence byte is 00 or 01');

        return $present === 1 ? $this->value($type['e']) : null;
      case 'union':
        $tag = ord($this->take(1));
        if ($tag >= count($type['f']))
          throw new PolypilerProtocol("tag $tag exceeds the " . count($type['f']) . ' alternatives of a union');

        return $type['f'][$tag]['k'] === 'null' ? null : $this->value($type['f'][$tag]);
    }

    throw new PolypilerProtocol("the image type {$type['k']} has no PHP value");
  }

}

// A little-endian integer of 1, 2, 4 or 8 bytes; an 8-byte one is always signed (i64), as PHP's int is.
function polypiler_integer(string $bytes, int $width, bool $signed): int {
  if ($width === 8)
    return unpack('P', $bytes)[1];

  $value = unpack([1 => 'C', 2 => 'v', 4 => 'V'][$width], $bytes)[1];
  $sign = 1 << (8 * $width - 1);
  return $signed && $value >= $sign ? $value - 2 * $sign : $value;
}

// ---- writing ----------------------------------------------------------------------------------------

const POLYPILER_RANGES = [
  'i8' => [-128, 127], 'u8' => [0, 255], 'i16' => [-32768, 32767], 'u16' => [0, 65535],
  'i32' => [-2147483648, 2147483647], 'u32' => [0, 4294967295], 'i64' => [PHP_INT_MIN, PHP_INT_MAX]
];

function polypiler_expect(bool $fits, mixed $value): void {
  if (!$fits)
    throw new PolypilerResultType(get_debug_type($value));
}

function polypiler_write(array $type, mixed $value): string {
  switch ($type['k']) {
    case 'int':
      polypiler_expect(is_int($value), $value);
      [$low, $high] = POLYPILER_RANGES[$type['n']];
      polypiler_expect($value >= $low && $value <= $high, $value);
      return $type['w'] === 8 ? pack('P', $value) : pack([1 => 'C', 2 => 'v', 4 => 'V'][$type['w']], $value & ((1 << (8 * $type['w'])) - 1));
    case 'float':
      polypiler_expect(is_float($value), $value);
      if ($type['w'] === 8)
        return pack('e', $value);

      $image = pack('g', $value);
      $back = unpack('g', $image)[1];
      polypiler_expect(is_nan($back) || $back === $value, $value);
      return $image;
    case 'bool':
      polypiler_expect(is_bool($value), $value);
      return $value ? "\x01" : "\x00";
    case 'bytes':
      polypiler_expect(is_string($value), $value);
      return pack('V', strlen($value)) . $value;
    case 'utf8':
      polypiler_expect(is_string($value) && preg_match('//u', $value) === 1, $value);
      return pack('V', strlen($value)) . $value;
    case 'seq':
      polypiler_expect(is_array($value) && array_is_list($value), $value);
      return pack('V', count($value)) . implode('', array_map(static fn (mixed $element): string => polypiler_write($type['e'], $element), $value));
    case 'opt':
      return $value === null ? "\x00" : "\x01" . polypiler_write($type['e'], $value);
    case 'union':
      foreach ($type['f'] as $tag => $alternative) {
        if ($alternative['k'] === 'null') {
          if ($value === null)
            return chr($tag);

          continue;
        }

        try {
          return chr($tag) . polypiler_write($alternative, $value);
        } catch (PolypilerResultType) {
        }
      }
  }

  throw new PolypilerResultType(get_debug_type($value));
}

// ---- traps ------------------------------------------------------------------------------------------

function polypiler_trap(Throwable $error): string {
  $name = get_class($error);
  foreach (POLYPILER_TRAPS as [$class, $pattern, $kind])
    if ($class === $name && ($pattern === null || preg_match($pattern, $error->getMessage()) === 1))
      return "!$kind $name";

  return "!other:$name $name";
}

// ---- the calls --------------------------------------------------------------------------------------

if (!isset($argv) || count($argv) !== 2)
  polypiler_protocol('the driver expects the input file as its one argument');

$input = file_get_contents($argv[1]);
ob_start();
foreach (POLYPILER_REQUIRES as $file)
  require_once __DIR__ . '/' . $file;
if (ob_get_clean() !== '')
  polypiler_protocol('a file wrote to standard output while it loaded');

if (!polypiler_defined()) {
  fwrite(STDERR, POLYPILER_EXPORT . ': not a defined function or static method of ' . implode(', ', POLYPILER_REQUIRES) . "\n");
  exit(98);
}

$parameters = polypiler_reflect()->getParameters();
if (POLYPILER_SIGNATURE === null) {
  $declared = static fn (?ReflectionType $type): ?string => $type === null ? null : (string) $type;
  fwrite(STDOUT, json_encode([
    'p' => array_map(static fn (ReflectionParameter $parameter): array => ['n' => $parameter->getName(), 't' => $declared($parameter->getType()), 'r' => $parameter->isPassedByReference()], $parameters),
    'r' => $declared(polypiler_reflect()->getReturnType())
  ], JSON_THROW_ON_ERROR | JSON_UNESCAPED_SLASHES) . "\n");
  exit(0);
}

$stated = POLYPILER_SIGNATURE['p'];
if (count($stated) !== count($parameters))
  polypiler_protocol('the stated signature has ' . count($stated) . ' parameter(s), the function ' . count($parameters));
foreach ($parameters as $position => $parameter)
  if ($parameter->isPassedByReference() !== ($stated[$position]['m'] !== 'in'))
    polypiler_protocol("parameter '{$stated[$position]['n']}' is " . ($stated[$position]['m'] === 'in' ? 'in' : $stated[$position]['m']) . ' in the stated signature but '
      . ($parameter->isPassedByReference() ? 'by reference' : 'by value') . ' in the function');

// One line per call; an empty line is a call without arguments, so a lone newline is one call.
$lines = $input === '' ? [] : explode("\n", str_ends_with($input, "\n") ? substr($input, 0, -1) : $input);
$answers = [];
foreach ($lines as $index => $line) {
  $number = $index + 1;
  if (strlen($line) % 2 !== 0 || strspn($line, '0123456789abcdef') !== strlen($line))
    polypiler_protocol("line $number is not an image in hexadecimal");

  $reader = new PolypilerReader(hex2bin($line));
  try {
    $arguments = array_map(static fn (array $parameter): mixed => $parameter['m'] === 'out' ? null : $reader->value($parameter['t']), $stated);
    if ($reader->rest() !== 0)
      throw new PolypilerProtocol("the input image has {$reader->rest()} byte(s) after the last argument");
  } catch (PolypilerProtocol $exception) {
    polypiler_protocol("line $number: {$exception->getMessage()}");
  }

  $result = null;
  $error = null;
  ob_start();
  try {
    $result = polypiler_call($arguments);
  } catch (Throwable $exception) {
    $error = $exception;
  }
  if (ob_get_clean() !== '')
    polypiler_protocol("call $number: the function under test wrote to standard output");

  if ($error !== null) {
    $answers[] = polypiler_trap($error);
    continue;
  }

  try {
    $image = POLYPILER_SIGNATURE['r'] === null ? '' : polypiler_write(POLYPILER_SIGNATURE['r'], $result);
    foreach ($stated as $position => $parameter)
      if ($parameter['m'] !== 'in')
        $image .= polypiler_write($parameter['t'], $arguments[$position]);
    $answers[] = bin2hex($image);
  } catch (PolypilerResultType $exception) {
    $answers[] = '!result-type ' . $exception->getMessage();
  }
}

fwrite(STDOUT, implode('', array_map(static fn (string $answer): string => "$answer\n", $answers)));
exit(0);
