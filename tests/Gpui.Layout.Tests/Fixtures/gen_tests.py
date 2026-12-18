#!/usr/bin/env python3
"""Translates Taffy's generated Rust fixture tests (border-box variants) into C# xUnit tests.

The fixtures come from https://github.com/DioxusLabs/taffy at tag v0.9.2 (the version Gpui.Layout ports):

    git clone --depth 1 --branch v0.9.2 https://github.com/DioxusLabs/taffy.git taffy
    python3 -I gen_tests.py taffy/tests/generated . flex,block,blockflex,leaf,grid,blockgrid,gridflex

Tests that use features Gpui.Layout does not port (content-box sizing, text-align, named grid lines and areas)
are skipped and listed.
"""
import os
import re
import sys

SRC = sys.argv[1]  # taffy/tests/generated
OUT = sys.argv[2]  # output directory
DIRS = sys.argv[3].split(',')


class Unsupported(Exception):
    pass


# ---------------- tokenizer ----------------
TOKEN_RE = re.compile(r'''
    (?P<ws>\s+)
  | (?P<str>"(?:\\.|[^"\\])*")
  | (?P<num>-?\d+(?:\.\d+)?(?:e-?\d+)?f32)
  | (?P<int>-?\d+(?:i16|u16))
  | (?P<path>[A-Za-z_][A-Za-z0-9_]*(?:::[A-Za-z_][A-Za-z0-9_]*)*)
  | (?P<dotdot>\.\.)
  | (?P<punct>[{}()\[\],:&;!.=])
''', re.X)


def tokenize(s):
    pos = 0
    out = []
    while pos < len(s):
        m = TOKEN_RE.match(s, pos)
        if not m:
            raise Unsupported(f"tokenize at {s[pos:pos+30]!r}")
        pos = m.end()
        kind = m.lastgroup
        if kind == 'ws':
            continue
        out.append((kind, m.group(kind)))
    return out


class Parser:
    def __init__(self, toks):
        self.t = toks
        self.i = 0

    def peek(self, k=0):
        return self.t[self.i + k] if self.i + k < len(self.t) else (None, None)

    def next(self):
        tok = self.t[self.i]
        self.i += 1
        return tok

    def expect(self, v):
        tok = self.next()
        if tok[1] != v:
            raise Unsupported(f"expected {v} got {tok}")
        return tok

    def expr(self):
        kind, val = self.peek()
        if kind == 'num':
            self.next()
            return ('num', float(val[:-3]))
        if kind == 'str':
            self.next()
            return ('str', val)
        if kind == 'int':
            self.next()
            return ('int', int(val[:-3]))
        if kind == 'punct' and val == '&':
            self.next()
            return self.expr()
        if kind == 'punct' and val == '[':
            self.next()
            items = []
            while self.peek()[1] != ']':
                items.append(self.expr())
                if self.peek()[1] == ',':
                    self.next()
            self.next()
            return ('array', items)
        if kind == 'path':
            self.next()
            if val == 'vec' and self.peek()[1] == '!':
                self.next()
                return self.expr()
            if self.peek()[1] == '(':
                self.next()
                args = []
                while self.peek()[1] != ')':
                    args.append(self.expr())
                    if self.peek()[1] == ',':
                        self.next()
                self.next()
                return ('call', val, args)
            if self.peek()[1] == '{':
                self.next()
                fields = {}
                while self.peek()[1] != '}':
                    if self.peek()[0] == 'dotdot':
                        self.next()
                        self.expr()  # Default::default()
                        continue
                    name = self.next()[1]
                    self.expect(':')
                    fields[name] = self.expr()
                    if self.peek()[1] == ',':
                        self.next()
                self.next()
                return ('struct', val, fields)
            return ('path', val)
        raise Unsupported(f"expr at {self.peek()}")


# ---------------- C# emission ----------------
def fnum(v):
    s = repr(float(v))
    if s.endswith('.0'):
        s = s[:-2]
    return s + 'f'


def scalar(e, ty):
    """ty in Dimension, LengthPercentage, LengthPercentageAuto"""
    if e[0] == 'call':
        name = e[1].split('::')[-1]
        args = e[2]
        if name in ('from_length', 'length'):
            return f"{ty}.Length({fnum(args[0][1])})"
        if name in ('from_percent', 'percent'):
            return f"{ty}.Percent({fnum(args[0][1])})"
        if name == 'auto':
            if ty == 'LengthPercentage':
                raise Unsupported('auto LP')
            return f"{ty}.Auto"
        if name == 'zero':
            return f"{ty}.Zero"
    if e[0] == 'path':
        name = e[1].split('::')[-1]
        if name == 'AUTO':
            return f"{ty}.Auto"
        if name == 'ZERO':
            return f"{ty}.Zero"
    raise Unsupported(f"scalar {e}")


def size_of(e, ty):
    if e[0] != 'struct' or not e[1].endswith('Size'):
        raise Unsupported(f"size {e}")
    f = e[2]
    w = scalar(f['width'], ty) if 'width' in f else default_scalar(ty)
    h = scalar(f['height'], ty) if 'height' in f else default_scalar(ty)
    return f"new Size<{ty}>({w}, {h})"


def default_scalar(ty):
    return f"{ty}.Auto" if ty == 'Dimension' else f"{ty}.Zero"


def rect_of(e, ty):
    if e[0] != 'struct' or not e[1].endswith('Rect'):
        raise Unsupported(f"rect {e}")
    f = e[2]
    parts = [scalar(f[k], ty) for k in ('left', 'right', 'top', 'bottom')]
    return f"new Rect<{ty}>({parts[0]}, {parts[1]}, {parts[2]}, {parts[3]})"


def enum_of(e, enum):
    if e[0] == 'call' and e[1] == 'Some':
        return enum_of(e[2][0], enum)
    if e[0] != 'path':
        raise Unsupported(f"enum {e}")
    parts = e[1].split('::')
    if parts[-2] != enum:
        raise Unsupported(f"enum type {e}")
    return f"{enum}.{parts[-1]}"


def num_of(e):
    if e[0] == 'call' and e[1] == 'Some':
        return num_of(e[2][0])
    if e[0] != 'num':
        raise Unsupported(f"num {e}")
    return fnum(e[1])


SUPPORTED_ENUMS = {
    'Display': {'Block', 'Flex', 'Grid', 'None'},
    'Position': {'Relative', 'Absolute'},
    'FlexDirection': {'Row', 'Column', 'RowReverse', 'ColumnReverse'},
    'FlexWrap': {'NoWrap', 'Wrap', 'WrapReverse'},
}


# ---------------- grid ----------------
def track_fn(e):
    """A TrackSizingFunction expression."""
    if e[0] == 'call':
        name = e[1].split('::')[-1]
        args = e[2]
        if name in ('length', 'from_length'):
            return f"TrackSizingFunction.Length({fnum(args[0][1])})"
        if name in ('percent', 'from_percent'):
            return f"TrackSizingFunction.Percent({fnum(args[0][1])})"
        if name in ('fr', 'from_fr'):
            return f"TrackSizingFunction.Fr({fnum(args[0][1])})"
        if name == 'auto':
            return "TrackSizingFunction.Auto"
        if name == 'min_content':
            return "TrackSizingFunction.MinContent"
        if name == 'max_content':
            return "TrackSizingFunction.MaxContent"
        if name == 'fit_content':
            return f"TrackSizingFunction.FitContent({scalar(args[0], 'LengthPercentage')})"
        if name == 'minmax':
            return f"TrackSizingFunction.MinMax({min_track(args[0])}, {max_track(args[1])})"
    raise Unsupported(f"track {e}")


def min_track(e):
    if e[0] == 'call':
        name = e[1].split('::')[-1]
        args = e[2]
        if name in ('length', 'from_length'):
            return f"MinTrackSizingFunction.Length({fnum(args[0][1])})"
        if name in ('percent', 'from_percent'):
            return f"MinTrackSizingFunction.Percent({fnum(args[0][1])})"
        if name == 'auto':
            return "MinTrackSizingFunction.Auto"
        if name == 'min_content':
            return "MinTrackSizingFunction.MinContent"
        if name == 'max_content':
            return "MinTrackSizingFunction.MaxContent"
    raise Unsupported(f"mintrack {e}")


def max_track(e):
    if e[0] == 'call':
        name = e[1].split('::')[-1]
        args = e[2]
        if name in ('length', 'from_length'):
            return f"MaxTrackSizingFunction.Length({fnum(args[0][1])})"
        if name in ('percent', 'from_percent'):
            return f"MaxTrackSizingFunction.Percent({fnum(args[0][1])})"
        if name in ('fr', 'from_fr'):
            return f"MaxTrackSizingFunction.Fr({fnum(args[0][1])})"
        if name == 'auto':
            return "MaxTrackSizingFunction.Auto"
        if name == 'min_content':
            return "MaxTrackSizingFunction.MinContent"
        if name == 'max_content':
            return "MaxTrackSizingFunction.MaxContent"
        if name == 'fit_content':
            return f"MaxTrackSizingFunction.FitContent({scalar(args[0], 'LengthPercentage')})"
    raise Unsupported(f"maxtrack {e}")


def template_component(e):
    if e[0] == 'call' and e[1].split('::')[-1] == 'repeat':
        count, tracks = e[2]
        if count[0] == 'call' and count[1].endswith('Count'):
            rc = f"RepetitionCount.Count({count[2][0][1]})"
        elif count[0] == 'path' and count[1].endswith('AutoFill'):
            rc = "RepetitionCount.AutoFill"
        elif count[0] == 'path' and count[1].endswith('AutoFit'):
            rc = "RepetitionCount.AutoFit"
        else:
            raise Unsupported(f"repeat {count}")
        inner = ', '.join(track_fn(t) for t in tracks[1])
        return f"GridTemplateComponent.Repeat({rc}, {inner})"
    return f"GridTemplateComponent.Track({track_fn(e)})"


def template_of(e):
    if e[0] != 'array':
        raise Unsupported(f"template {e}")
    return '[' + ', '.join(template_component(x) for x in e[1]) + ']'


def auto_tracks_of(e):
    if e[0] != 'array':
        raise Unsupported(f"autotracks {e}")
    return '[' + ', '.join(track_fn(x) for x in e[1]) + ']'


def placement_of(e):
    if e[0] == 'call':
        name = e[1].split('::')[-1]
        if name in ('line', 'Line'):
            return f"GridPlacement.Line({e[2][0][1]})"
        if name in ('span', 'Span'):
            return f"GridPlacement.Span({e[2][0][1]})"
    if e[0] == 'path' and e[1].split('::')[-1] == 'Auto':
        return "GridPlacement.Auto"
    if e[0] == 'call' and e[1].split('::')[-1] == 'auto':
        return "GridPlacement.Auto"
    raise Unsupported(f"placement {e}")


def grid_line_of(e):
    if e[0] != 'struct' or not e[1].endswith('Line'):
        raise Unsupported(f"gridline {e}")
    f = e[2]
    start = placement_of(f['start']) if 'start' in f else 'GridPlacement.Auto'
    end = placement_of(f['end']) if 'end' in f else 'GridPlacement.Auto'
    return f"new Line<GridPlacement>({start}, {end})"


def style_of(e):
    if e[0] != 'struct' or not e[1].endswith('Style'):
        raise Unsupported(f"style {e}")
    out = []
    for name, v in e[2].items():
        if name == 'box_sizing':
            if enum_of(v, 'BoxSizing') == 'BoxSizing.ContentBox':
                raise Unsupported('content box')
            continue
        if name in ('display', 'position', 'flex_direction', 'flex_wrap'):
            enum = {'display': 'Display', 'position': 'Position', 'flex_direction': 'FlexDirection', 'flex_wrap': 'FlexWrap'}[name]
            val = enum_of(v, enum)
            if val.split('.')[1] not in SUPPORTED_ENUMS[enum]:
                raise Unsupported(val)
            out.append(f"{camel(name)} = {val}")
        elif name in ('align_items', 'align_self', 'align_content', 'justify_content'):
            enum = camel(name)
            out.append(f"{enum} = {enum_of(v, enum)}")
        elif name == 'overflow':
            f = v[2]
            out.append(f"Overflow = new Point<Overflow>({enum_of(f['x'], 'Overflow')}, {enum_of(f['y'], 'Overflow')})")
        elif name in ('scrollbar_width', 'flex_grow', 'flex_shrink', 'aspect_ratio'):
            out.append(f"{camel(name)} = {num_of(v)}")
        elif name in ('size', 'min_size', 'max_size'):
            out.append(f"{camel(name)} = {size_of(v, 'Dimension')}")
        elif name == 'gap':
            out.append(f"Gap = {size_of(v, 'LengthPercentage')}")
        elif name in ('margin', 'inset'):
            out.append(f"{camel(name)} = {rect_of(v, 'LengthPercentageAuto')}")
        elif name in ('padding', 'border'):
            out.append(f"{camel(name)} = {rect_of(v, 'LengthPercentage')}")
        elif name in ('grid_template_rows', 'grid_template_columns'):
            out.append(f"{camel(name)} = {template_of(v)}")
        elif name in ('grid_auto_rows', 'grid_auto_columns'):
            out.append(f"{camel(name)} = {auto_tracks_of(v)}")
        elif name in ('grid_row', 'grid_column'):
            out.append(f"{camel(name)} = {grid_line_of(v)}")
        elif name == 'grid_auto_flow':
            out.append(f"GridAutoFlow = {enum_of(v, 'GridAutoFlow')}")
        elif name == 'justify_items':
            out.append(f"JustifyItems = {enum_of(v, 'JustifyItems').replace('JustifyItems.', 'AlignItems.')}")
        elif name == 'justify_self':
            out.append(f"JustifySelf = {enum_of(v, 'JustifySelf').replace('JustifySelf.', 'AlignSelf.')}")
        elif name == 'flex_basis':
            out.append(f"FlexBasis = {scalar(v, 'Dimension')}")
        else:
            raise Unsupported(f"field {name}")
    if not out:
        return "new LayoutStyle()"
    return "new LayoutStyle { " + ", ".join(out) + " }"


def camel(s):
    return ''.join(p[:1].upper() + p[1:] for p in s.split('_'))


def available_of(e):
    if e[0] == 'path' and e[1].endswith('MAX_CONTENT'):
        return "LayoutSize.MaxContent"
    if e[0] == 'path' and e[1].endswith('MIN_CONTENT'):
        return "LayoutSize.MinContent"
    if e[0] == 'struct':
        f = e[2]
        return f"new Size<AvailableSpace>({avail_one(f['width'])}, {avail_one(f['height'])})"
    raise Unsupported(f"available {e}")


def avail_one(e):
    if e[0] == 'path':
        n = e[1].split('::')[-1]
        if n in ('MaxContent', 'MinContent'):
            return f"AvailableSpace.{n}"
    if e[0] == 'call' and e[1].endswith('Definite'):
        return f"AvailableSpace.Definite({fnum(e[2][0][1])})"
    raise Unsupported(f"avail {e}")


def context_of(e):
    if e[0] == 'call' and e[1].endswith('ahem_text'):
        text = e[2][0][1]
        mode = e[2][1][1].split('::')[-1]
        text = text.replace('\\u{200b}', '\\u200b')
        return f"new AhemTextMeasure({text}, WritingMode.{mode})"
    raise Unsupported(f"context {e}")


def translate_fn(name, body):
    lines = []
    # statements: split at top-level ';'
    stmts = split_statements(body)
    current = None
    for st in stmts:
        st = st.strip()
        if not st or st.startswith('#[allow') or st.startswith('use ') or st.startswith('println') or st.startswith('taffy.print_tree'):
            continue
        st = re.sub(r'^#\[cfg\(feature = "content_size"\)\]\s*', '', st)
        st = re.sub(r'\s*::\s*', '::', st)
        st = re.sub(r'\s*\.\s*(new_leaf_with_context|new_leaf|new_with_children|unwrap)\s*\(', r'.\1(', st)
        st = re.sub(r'unwrap\(\s*\)', 'unwrap()', st)
        if st.startswith('#['):
            raise Unsupported(f"attr {st[:40]}")
        m = re.match(r'let mut taffy = crate::new_test_tree\(\)$', st)
        if m:
            lines.append("var tree = new LayoutTree();")
            continue
        m = re.match(r'let (node\w*) =\s*taffy\s*\.(new_leaf|new_leaf_with_context|new_with_children)\((.*)\)\s*\.unwrap\(\)$', st, re.S)
        if m:
            var, kind, args = m.groups()
            p = Parser(tokenize(args))
            style = style_of(p.expr())
            if kind == 'new_leaf':
                lines.append(f"var {var} = tree.NewLeaf({style});")
            elif kind == 'new_leaf_with_context':
                p.expect(',')
                ctx = context_of(p.expr())
                lines.append(f"var {var} = tree.NewLeafWithMeasure({style}, {ctx});")
            else:
                p.expect(',')
                arr = p.expr()
                kids = ', '.join(x[1] for x in arr[1])
                lines.append(f"var {var} = tree.NewWithChildren({style}, [{kids}]);")
            continue
        m = re.match(r'taffy\s*\.compute_layout_with_measure\((.*)\)\s*\.unwrap\(\)$', st, re.S)
        if m:
            p = Parser(tokenize(m.group(1)))
            root = p.expr()[1]
            p.expect(',')
            avail = available_of(p.expr())
            lines.append(f"tree.ComputeLayout({root}, {avail});")
            continue
        if st == 'taffy.disable_rounding()':
            lines.append("tree.UseRounding = false;")
            continue
        m = re.match(r'assert!\(\s*\((size\.width|size\.height|location\.x|location\.y) - (-?[\d.e-]+)f32\)\.abs\(\) < 0\.1,', st)
        if m:
            prop = {'size.width': 'Size.Width', 'size.height': 'Size.Height', 'location.x': 'Location.X', 'location.y': 'Location.Y'}[m.group(1)]
            lines.append(f'Fixture.CheckApprox({fnum(float(m.group(2)))}, layout.{prop}, "{current}.{prop}");')
            continue
        m = re.match(r'let layout = taffy\.layout\((node\w*)\)\.unwrap\(\)$', st)
        if m:
            current = m.group(1)
            lines.append(f"layout = tree.GetLayout({current});")
            continue
        if st.startswith('let Layout {'):
            continue
        m = re.match(r'assert_eq!\(\s*(size\.width|size\.height|location\.x|location\.y|layout\.scroll_width\(\)|layout\.scroll_height\(\)),\s*(-?[\d.e-]+)f32,', st)
        if m:
            prop = {
                'size.width': 'Size.Width', 'size.height': 'Size.Height',
                'location.x': 'Location.X', 'location.y': 'Location.Y',
                'layout.scroll_width()': 'ScrollWidth', 'layout.scroll_height()': 'ScrollHeight',
            }[m.group(1)]
            lines.append(f'Fixture.Check({fnum(float(m.group(2)))}, layout.{prop}, "{current}.{prop}");')
            continue
        raise Unsupported(f"stmt {st[:80]}")
    return lines


def split_statements(body):
    out = []
    depth = 0
    cur = []
    in_str = False
    i = 0
    while i < len(body):
        c = body[i]
        if in_str:
            cur.append(c)
            if c == '\\':
                cur.append(body[i + 1])
                i += 2
                continue
            if c == '"':
                in_str = False
        else:
            if c == '"':
                in_str = True
            if c in '([{':
                depth += 1
            elif c in ')]}':
                depth -= 1
            if c == ';' and depth == 0:
                out.append(''.join(cur))
                cur = []
                i += 1
                continue
            cur.append(c)
        i += 1
    if ''.join(cur).strip():
        out.append(''.join(cur))
    return out


FN_RE = re.compile(r'#\[test\]\s*#\[allow\(non_snake_case\)\]\s*fn (\w+)\(\) \{\n(.*?)\n\}\n', re.S)


def main():
    total = 0
    skipped = {}
    for d in DIRS:
        methods = []
        for fname in sorted(os.listdir(os.path.join(SRC, d))):
            if not fname.endswith('.rs') or fname == 'mod.rs':
                continue
            src = open(os.path.join(SRC, d, fname)).read()
            for m in FN_RE.finditer(src):
                name, body = m.group(1), m.group(2)
                if not name.endswith('__border_box'):
                    continue
                try:
                    lines = translate_fn(name, body)
                except Unsupported as ex:
                    key = str(ex).split(' ')[0] + ' ' + (str(ex).split(' ')[1] if len(str(ex).split(' ')) > 1 else '')
                    skipped.setdefault(key, []).append(f"{d}/{name}")
                    continue
                test_name = name[: -len('__border_box')]
                body_cs = '\n'.join('        ' + l for l in lines)
                methods.append(
                    f"    [Fact]\n    public void {test_name}()\n    {{\n"
                    f"{body_cs.replace('var tree = new LayoutTree();', 'var tree = new LayoutTree();' + chr(10) + '        NodeLayout layout;', 1)}\n    }}\n")
                total += 1
        cls = camel(d) + 'FixtureTests'
        with open(os.path.join(OUT, f"{cls}.g.cs"), 'w') as f:
            f.write("// <auto-generated>\n// Translated from Taffy's generated fixture tests (taffy/tests/generated/"
                    f"{d}, border-box variants) by the script in tests/Gpui.Layout.Tests/Fixtures/gen_tests.py.\n// </auto-generated>\n")
            f.write("#pragma warning disable\n\nnamespace Gpui.Layout.Tests.Fixtures;\n\n")
            f.write(f"public sealed class {cls}\n{{\n")
            f.write('\n'.join(methods))
            f.write("}\n")
    print("generated", total)
    for k, v in sorted(skipped.items(), key=lambda kv: -len(kv[1])):
        print(f"skipped {len(v):4} {k}: {', '.join(v[:3])}")


main()
