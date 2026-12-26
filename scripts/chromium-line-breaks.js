// Regenerates tests/Gpui.Tests/Data/Chromium/line-breaks-*.txt: the line break opportunities Chromium takes
// (`white-space: normal; word-break: normal; line-break: auto; overflow-wrap: normal`) for a corpus of strings,
// the ground truth for GPUI's port-only `LineBreakRules.Css` (`CssLineBreakTests`).
//
//   NODE_PATH=$(npm root -g) node scripts/chromium-line-breaks.js
//
// Each string is laid out in a zero-width box, so every opportunity is taken; a break is where a character starts a
// lower line than the one before it (spaces hang, so the first character after a space run starts the line).
// The soft hyphens' hyphens (`hyphens: manual`) don't move break positions.
const fs = require('fs');
const path = require('path');
const { chromium } = require('playwright');

const out = path.join(__dirname, '..', 'tests', 'Gpui.Tests', 'Data', 'Chromium');
const cp = (s) => String.fromCodePoint(s);

async function breaksOf(page, strings) {
  const result = [];
  for (let start = 0; start < strings.length; start += 2000) {
    const batch = strings.slice(start, start + 2000);
    result.push(...await page.evaluate((strings) => {
      const host = document.createElement('div');
      host.style.cssText = 'width:0;font:16px sans-serif;white-space:normal;word-break:normal;overflow-wrap:normal;line-break:auto;hyphens:manual;';
      document.body.appendChild(host);
      const out = [];
      const r = document.createRange();
      for (const s of strings) {
        const d = document.createElement('div');
        d.textContent = s;
        host.appendChild(d);
        const t = d.firstChild;
        const breaks = [];
        let lastTop = null;
        for (let i = 0; i < s.length; i++) {
          const c = s.charCodeAt(i);
          if (c >= 0xDC00 && c <= 0xDFFF) continue;
          r.setStart(t, i);
          r.setEnd(t, i + ((c >= 0xD800 && c <= 0xDBFF) ? 2 : 1));
          const rects = r.getClientRects();
          if (rects.length === 0) continue;
          // Spaces hang (or collapse) and never start a line. After a soft hyphen break, a character's range starts with
          // the hyphen Blink inserts on the previous line: take its last box (a soft hyphen's first).
          if (/[ \t\n]/.test(s[i])) continue;
          const top = s[i] === '\u00AD' ? rects[0].top : rects[rects.length - 1].top;
          if (lastTop !== null && top > lastTop + 0.5) breaks.push(i);
          lastTop = top;
        }
        out.push(breaks);
      }
      host.remove();
      return out;
    }, batch));
  }
  return result;
}

// Blink's fast pair table range ('!'..U+00FF, C1 controls left out): every pair alone.
const fastChars = [];
for (let c = 0x21; c <= 0x7E; c++) fastChars.push(c);
for (let c = 0xA0; c <= 0xFF; c++) fastChars.push(c);

// Characters around which ICU decides, plus representatives of the fast range, paired in context.
const mixChars = [
  ...'a1-/()"\'.,!?%$&+#*:;<>@[]{}_~|\\^=`'.split('').map(c => c.codePointAt(0)),
  0xA0, 0xAD, 0xAB, 0xBB, 0xBF, 0xA1, 0xB0, 0xA3, 0xA7, 0xB7, 0xE9, 0xD7,
  0x2010, 0x2011, 0x2012, 0x2013, 0x2014, 0x2015, 0x2018, 0x2019, 0x201A, 0x201C, 0x201D, 0x201E, 0x2026, 0x2022,
  0x2027, 0x2030, 0x2032, 0x2039, 0x203A, 0x203C, 0x2044, 0x2047,
  0x2002, 0x2003, 0x2007, 0x2009, 0x200A, 0x202F, 0x205F, 0x3000, 0x1680,
  0x200B, 0x200C, 0x200D, 0x2060, 0xFEFF,
  0x20AC, 0x20B9, 0x2212, 0x221E, 0x2116,
  0x4E2D, 0x6587, 0x3042, 0x3041, 0x30A2, 0x30A1, 0x30FC, 0x3001, 0x3002, 0x300C, 0x300D, 0x3008, 0xFF08, 0xFF09,
  0xFF01, 0xFF1F, 0xFF0C, 0x30FB, 0x3005, 0x309D, 0xFF5E, 0x301C, 0xFF21, 0xFF11, 0x20000,
  0xAC00, 0xAC01, 0x1100, 0x1161, 0x11A8,
  0x1F600, 0x1F44D, 0x1F3FD, 0x2764, 0x1F1E9, 0x1F1EA, 0x2600, 0x26A1, 0x1F468, 0x1F3F3, 0xFE0F, 0x20E3,
  0x0301, 0x05D0, 0x05BE, 0x0627, 0x0661, 0x0915, 0x094D, 0x093F, 0x0964, 0x0F0B, 0x1361, 0x02C8, 0x00B4,
  0x25CC, 0xFE10, 0x2E3A, 0x2E80, 0x1F10, 0x0391,
];
const contexts = ['a', '\u4E2D', '1'];

// Sentences: URLs, paths, numbers, quotes, brackets, emoji sequences, CJK, spaces of every kind.
const sentences = [
  'mount/removal back/forward and/or input/output',
  'random 5-10 seconds, pages 3-4, A-1 and x-5, -5 or (-5), a -5 b, 1234-5678, ABCD-1234',
  'http://example.com/path/to/file.html?query=a&b=c#frag https://www.example.org/a-b_c/d.e',
  'C:\\Users\\name\\Documents\\file.txt and /usr/local/share/fonts/truetype/x.ttf',
  'user@example.com, @mention, #hashtag, $100, 100%, €50, 50€, £3.50, 3.14159, 1,000,000.00',
  'e.g. i.e. etc. Mr. Smith... What?! Really?? Yes!!! (parenthesized) [bracketed] {braced} <angled>',
  'He said "hello" and \'goodbye\'; then “curly” ‘single’ «guillemets» „German“ ‚low‘ ›one‹',
  'it\u2019s don\u2019t rock\u2019n\u2019roll \u2018quoted\u2019 \u201Cdouble\u201D a\u2019b 中\u2019文',
  'foo\u2014bar foo \u2014 bar 1\u20132 a\u2013b a\u2010b a\u2011b a\u2012b a\u2015b 10\u221220 x\u2212y',
  'one\u2026two \u2026three four\u2026 five\u2026\u2026six seven\u00B7eight nine\u2022ten',
  'non\u00A0breaking a\u202Fb 10\u2007000 x\u2060y zero\u200Bwidth soft\u00ADhyphen in\u00ADcom\u00ADpre\u00ADhen\u00ADsi\u00ADble',
  'em\u2003space en\u2002space thin\u2009space hair\u200Aspace ideo\u3000space ogham\u1680space math\u205Fspace',
  'tab\tseparated\twords and  double  spaces   triple',
  '日本語のテキストを、改行します。「括弧」（全角）と ASCII を混ぜる。ーとァィゥ、々ゝ。',
  '中文文本，标点符号。“引号”和《书名号》！？……——破折号',
  '한국어 텍스트 줄바꿈 테스트입니다. 가나다라마바사',
  'emoji 😀👍🏽 family 👨‍👩‍👧‍👦 flags 🇩🇪🇫🇷 keycap 1️⃣ heart ❤️ sun ☀️ text😀text 中😀中',
  'Hebrew עברית־טקסט and Arabic العربية ١٢٣ mixed',
  'Devanagari हिन्दी पाठ। Tibetan བོད་ཡིག་ Ethiopic ኢትዮጵያ፡ቋንቋ',
  'snake_case kebab-case camelCase dot.case path/case pipe|case back\\slash a+b=c a*b a^b a~b a`b',
  '(a)(b) [a][b] {a}{b} a(b) a[b] a{b} a<b a>b a=(b) "a"(b) 1(2) 1[2] x?(y) x!(y) -(x) $(x)',
  'a)b a]b a}b a,b a.b a:b a;b a!b a?b a"b a\'b a#b a%b a&b a@b',
  '1/2 3/4 12:30 2024-12-25 25.12.2024 v1.2.3-beta+build.5 #1 No.5 \u21165',
  'x--y x---y -- --- ---- a- -b - a - b',
  '¿Qué? ¡Hola! 50°C 20×30 ±5 §3 ¶2 ©2024 ®™ a·b',
  'Ｆｕｌｌｗｉｄｔｈ　ＡＳＣＩＩ　１２３　！？',
  'ZWJ a\u200Db ZWNJ a\u200Cb BOM a\uFEFFb combining e\u0301 a\u0308\u0301b',
  'The quick brown fox jumps over the lazy dog. Pack my box with five dozen liquor jugs!',
  'Lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor incididunt ut labore.',
  'if (x > 0 && y < 10) { return foo(bar[i], baz.qux); } else { throw new Error("oops"); }',
  '{"key": "value", "list": [1, 2, 3], "nested": {"a": true, "b": null}}',
  '**bold** _italic_ `code` [link](https://example.com) # heading > quote - item 1. item',
  'Drag the file onto the window, or press Ctrl+O / Cmd+O to open it. Shift+Click selects a range.',
  'Version 2.0.1 (build 1234) — released 2024-06-01; see CHANGELOG.md for details (breaking changes!).',
  'Ein Beispiel: Straßenbahn-Haltestelle, „Anführungszeichen“ und Gedankenstriche – wie hier – sind üblich.',
  'Un exemple : « guillemets » ; ponctuation ! question ? deux-points : oui.',
  'Пример текста на русском языке, с пунктуацией — и тире.',
  'Ελληνικά κείμενο, με σημεία στίξης· και ερωτηματικό;',
  'ASCII art: <-- --> <=> ==> ... ___ *** +++ ### ~~~ ||| /// \\\\\\',
  'Prices: US$5, ¥500, ₩1000, 5 €, 10%, ±3°, ½ cup, 3×4=12, 2^10, x², ¼',
  'Time 10:30 a.m., 25/12/2024, phone +1 (555) 123-4567, ISBN 978-3-16-148410-0',
  '日本語と English が混在する文章（かっこ）や「引用」、そして 123 の数字。',
  '東京都渋谷区神宮前１－２－３　ビル５Ｆ（受付）',
  'ジャバスクリプト・プログラミング入門ー基礎から応用までー',
  '中文、English、日本語の混合テキスト：测试！',
  'Thai-free: emoji at ends 😀 and 🙂 between words, flags 🇺🇸🇬🇧🇯🇵 in a row',
  'a—b—c a–b–c a-b-c a‐b‐c a‑b‑c a/b/c a\\b\\c a|b|c a_b_c a.b.c a,b,c a;b;c a:b:c',
  '(a) (b) [c] {d} <e> «f» ‹g› „h“ “i” ‘j’ "k" \'l\' 「m」 『n』 【o】 〈p〉 《q》',
  'x-1 x-a 1-x 1-1 --1 -1- a--b a-(b) a-[b] (-1) [-1] {-1} $-1 %-1 #-1',
];

// Deterministic random strings over the characters above (mulberry32), to exercise context.
function rng(seed) {
  return () => {
    seed |= 0; seed = seed + 0x6D2B79F5 | 0;
    let t = Math.imul(seed ^ seed >>> 15, 1 | seed);
    t = t + Math.imul(t ^ t >>> 7, 61 | t) ^ t;
    return ((t ^ t >>> 14) >>> 0) / 4294967296;
  };
}
const random = rng(20241225);
const fuzzPool = [...mixChars, 0x20, 0x20, 0x20, 0x61, 0x62, 0x31, 0x4E2D];
const fuzz = [];
for (let i = 0; i < 3000; i++) {
  let s = 'x';
  const len = 4 + Math.floor(random() * 10);
  for (let k = 0; k < len; k++) s += cp(fuzzPool[Math.floor(random() * fuzzPool.length)]);
  fuzz.push(s + 'x');
}

(async () => {
  const browser = await chromium.launch();
  const page = await browser.newPage();
  await page.setContent('<!doctype html><html lang="en"><body></body></html>');

  // Pairs: one line per first character, one digit per second character (1 = break between them).
  const pairStrings = [];
  for (const a of fastChars) for (const b of fastChars) pairStrings.push(cp(a) + cp(b));
  const pairBreaks = await breaksOf(page, pairStrings);
  let lines = ['# Chromium ' + browser.version() + ': break between two characters alone (Blink\'s fast pair table range).',
    '# columns: ' + fastChars.map(c => c.toString(16).toUpperCase()).join(' ')];
  for (let i = 0; i < fastChars.length; i++) {
    let row = fastChars[i].toString(16).toUpperCase() + '\t';
    for (let j = 0; j < fastChars.length; j++) row += pairBreaks[i * fastChars.length + j].includes(1) ? '1' : '0';
    lines.push(row);
  }
  fs.writeFileSync(path.join(out, 'line-breaks-pairs.txt'), lines.join('\n') + '\n');

  // Mixed pairs in context x c1 c2 x: a hex digit per pair with bit k set when Chromium breaks before position k + 1.
  lines = ['# Chromium ' + browser.version() + ': breaks in x c1 c2 x for each context x; one hex digit per (c1, c2), bit k = break before index k + 1 (UTF-16 lengths of c1, c2 counted).',
    '# columns: ' + mixChars.map(c => c.toString(16).toUpperCase()).join(' ')];
  for (const x of contexts) {
    const strings = [];
    for (const a of mixChars) for (const b of mixChars) strings.push(x + cp(a) + cp(b) + x);
    const breaks = await breaksOf(page, strings);
    lines.push('context ' + x.codePointAt(0).toString(16).toUpperCase());
    for (let i = 0; i < mixChars.length; i++) {
      let row = mixChars[i].toString(16).toUpperCase() + '\t';
      for (let j = 0; j < mixChars.length; j++) {
        const a = cp(mixChars[i]), b = cp(mixChars[j]);
        // positions: 1 = x|c1, 2 = c1|c2, 3 = c2|x (as code point boundaries)
        const p1 = 1, p2 = 1 + a.length, p3 = 1 + a.length + b.length;
        const bs = breaks[i * mixChars.length + j];
        row += ((bs.includes(p1) ? 1 : 0) | (bs.includes(p2) ? 2 : 0) | (bs.includes(p3) ? 4 : 0)).toString(16);
      }
      lines.push(row);
    }
  }
  fs.writeFileSync(path.join(out, 'line-breaks-context.txt'), lines.join('\n') + '\n');

  // Sentences: JSON [text, [break indices]] per line.
  const sentenceBreaks = await breaksOf(page, sentences);
  lines = sentences.map((s, i) => JSON.stringify([s, sentenceBreaks[i]]));
  fs.writeFileSync(path.join(out, 'line-breaks-sentences.jsonl'), lines.join('\n') + '\n');
  const fuzzBreaks = await breaksOf(page, fuzz);
  lines = fuzz.map((s, i) => JSON.stringify([s, fuzzBreaks[i]]));
  fs.writeFileSync(path.join(out, 'line-breaks-random.jsonl'), lines.join('\n') + '\n');
  console.log('Chromium', browser.version(), pairStrings.length, 'pairs,', contexts.length * mixChars.length ** 2, 'pairs in context,',
    sentences.length, 'sentences,', fuzz.length, 'random strings');
  await browser.close();
})();
