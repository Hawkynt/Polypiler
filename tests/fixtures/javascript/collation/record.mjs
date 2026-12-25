// Records what node's localeCompare without locales or options gives on pairs of ASCII strings (#3007),
// one pair a line in the format of golden/pairs.golden:
//   <JSON string a> TAB <JSON string b> TAB <a.localeCompare(b)>
//
//   node tests/fixtures/javascript/collation/record.mjs 2000 > tests/fixtures/javascript/collation/golden/pairs.golden
//
// The pairs come from a fixed xorshift32 seed, so a count makes the same pairs every time, and the first
// pairs of a larger count are those of a smaller one. A string has 0 to 6 code units, more often than not
// from a mix of letters of both cases, digits, the space and punctuation, else any of the 128 of ASCII,
// the ignorable control characters among them. The golden file was recorded by node 22.23 (ICU 78.3, CLDR 48)
// with the default locale de-DE.

const count = Number(process.argv[2] ?? 2000);
let state = 0x3007;
const next = () => { state ^= state << 13; state >>>= 0; state ^= state >>> 17; state ^= state << 5; state >>>= 0; return state; };
const mix = 'aAbBzZ09 -_.,$~';
const draw = () => {
  let text = '';
  for (let length = next() % 7; length > 0; --length)
    text += next() % 10 < 6 ? mix[next() % mix.length] : String.fromCharCode(next() % 128);
  return text;
};
const lines = [];
for (let index = 0; index < count; ++index) {
  const a = draw(), b = draw();
  lines.push(`${JSON.stringify(a)}\t${JSON.stringify(b)}\t${a.localeCompare(b)}`);
}
process.stdout.write(lines.join('\n') + '\n');
