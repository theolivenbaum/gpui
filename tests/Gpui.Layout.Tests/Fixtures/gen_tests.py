#!/usr/bin/env python3
"""Translates Taffy's XML fixture tests (border-box, left-to-right variants) into C# xUnit tests.

The fixtures come from https://github.com/DioxusLabs/taffy at tag v0.16.1 (the version GPUI ships and
Gpui.Layout ports):

    git clone --depth 1 --branch v0.16.1 https://github.com/DioxusLabs/taffy.git taffy
    python3 -I gen_tests.py taffy/tests/xml . flex,block,blockflex,leaf,grid,blockgrid,gridflex

Each test mirrors `run_xml_test` in taffy/tests/xml.rs: the tree is built from `<input>`, laid out within
`<viewport>` (rounding per `use-rounding`), and every node's location and size are compared with
`<expectations>` within 0.1. Scroll sizes and resolved track lists are not compared (GPUI builds Taffy without
`content_size` and `detailed_layout_info`).

Tests that use features GPUI's style cannot express, and which Gpui.Layout therefore does not port, are skipped
and listed: right-to-left `direction`, floats, `contain`, `display: flow-root`, `text-align`, sizing keywords
(`stretch`, `fit-content`, `min-content`, `max-content`) as sizes or flex bases, `safe`/`unsafe` alignment,
`self-start`/`self-end`, `flex-wrap: balance`, `flex-line-count`, named grid lines content-box sizing and `position: static`.
"""
import os
import re
import sys
import xml.etree.ElementTree as ET

SRC = sys.argv[1]  # taffy/tests/xml
OUT = sys.argv[2]  # output directory
DIRS = sys.argv[3].split(',')
SUFFIX = '__border_box_ltr'


class Unsupported(Exception):
    pass


def fnum(v):
    s = repr(float(v))
    if s.endswith('.0'):
        s = s[:-2]
    return s + 'f'


def length_like(v, ty, allow_auto=True):
    v = v.strip()
    if v == 'auto':
        if not allow_auto:
            raise Unsupported('auto-length')
        return f"{ty}.Auto"
    m = re.fullmatch(r'(-?[\d.]+(?:e-?\d+)?)px', v)
    if m:
        return f"{ty}.Length({fnum(m.group(1))})"
    m = re.fullmatch(r'(-?[\d.]+(?:e-?\d+)?)%', v)
    if m:
        return f"{ty}.Percent({fnum(float(m.group(1)) / 100)})"
    m = re.fullmatch(r'-?[\d.]+', v)
    if m and float(v) == 0:
        return f"{ty}.Length(0f)"
    raise Unsupported(f"length:{v}")


ALIGN = {
    'start': 'Start', 'end': 'End', 'flex-start': 'FlexStart', 'flex-end': 'FlexEnd', 'center': 'Center',
    'baseline': 'Baseline', 'stretch': 'Stretch',
}
CONTENT = {
    'start': 'Start', 'end': 'End', 'flex-start': 'FlexStart', 'flex-end': 'FlexEnd', 'center': 'Center',
    'stretch': 'Stretch', 'space-between': 'SpaceBetween', 'space-evenly': 'SpaceEvenly',
    'space-around': 'SpaceAround',
}


def align_of(v, table, enum, attr):
    v = v.strip()
    if v == 'normal' or (v == 'auto' and attr in ('align-self', 'justify-self')):
        return None
    if v not in table:
        raise Unsupported(f"{attr}:{v}")
    return f"{enum}.{table[v]}"


def track_breadth(v, kind):
    """kind: 'track' (TrackSizingFunction), 'min' or 'max'."""
    v = v.strip()
    ty = {'track': 'TrackSizingFunction', 'min': 'MinTrackSizingFunction', 'max': 'MaxTrackSizingFunction'}[kind]
    if v == 'auto':
        return f"{ty}.Auto"
    if v == 'min-content':
        return f"{ty}.MinContent"
    if v == 'max-content':
        return f"{ty}.MaxContent"
    m = re.fullmatch(r'(-?[\d.]+)px', v)
    if m:
        return f"{ty}.Length({fnum(m.group(1))})"
    m = re.fullmatch(r'(-?[\d.]+)%', v)
    if m:
        return f"{ty}.Percent({fnum(float(m.group(1)) / 100)})"
    m = re.fullmatch(r'(-?[\d.]+)fr', v)
    if m:
        if kind == 'min':
            raise Unsupported('fr-min')
        return f"{ty}.Fr({fnum(m.group(1))})"
    m = re.fullmatch(r'fit-content\((.*)\)', v)
    if m:
        if kind == 'min':
            raise Unsupported('fit-content-min')
        return f"{ty}.FitContent({length_like(m.group(1), 'LengthPercentage', False)})"
    raise Unsupported(f"track:{v}")


def split_top(s):
    """Splits a track list on whitespace outside parentheses."""
    out, depth, cur = [], 0, ''
    for c in s:
        if c == '(':
            depth += 1
        elif c == ')':
            depth -= 1
        if c.isspace() and depth == 0:
            if cur:
                out.append(cur)
            cur = ''
        else:
            cur += c
    if cur:
        out.append(cur)
    return out


def track_fn(v):
    m = re.fullmatch(r'minmax\((.*),(.*)\)', v)
    if m:
        return f"TrackSizingFunction.MinMax({track_breadth(m.group(1), 'min')}, {track_breadth(m.group(2), 'max')})"
    return track_breadth(v, 'track')


def template_of(v):
    if '[' in v:
        raise Unsupported('named-lines')
    v = v.strip()
    if v == 'none':
        return '[]'
    parts = []
    for tok in split_top(v):
        m = re.fullmatch(r'repeat\(\s*([^,]+),(.*)\)', tok)
        if m:
            count = m.group(1).strip()
            if count == 'auto-fill':
                rc = 'RepetitionCount.AutoFill'
            elif count == 'auto-fit':
                rc = 'RepetitionCount.AutoFit'
            else:
                rc = f"RepetitionCount.Count({int(count)})"
            inner = ', '.join(track_fn(t) for t in split_top(m.group(2)))
            parts.append(f"GridTemplateComponent.Repeat({rc}, {inner})")
        else:
            parts.append(f"GridTemplateComponent.Track({track_fn(tok)})")
    return '[' + ', '.join(parts) + ']'


def auto_tracks_of(v):
    return '[' + ', '.join(track_fn(t) for t in split_top(v.strip())) + ']'


def placement_of(v):
    v = v.strip()
    if v == 'auto':
        return 'GridPlacement.Auto'
    m = re.fullmatch(r'span (\d+)', v)
    if m:
        return f"GridPlacement.Span({m.group(1)})"
    m = re.fullmatch(r'-?\d+', v)
    if m:
        return f"GridPlacement.Line({v})"
    raise Unsupported('named-lines')


SKIP_ATTRS = {
    'float': 'float', 'clear': 'float', 'contain': 'contain', 'text-align': 'text-align',
    'flex-line-count': 'flex-balance',
}
IGNORED_ATTRS = {'writing-mode'}


def style_of(el):
    a = el.attrib
    out = []
    for k in a:
        if k in SKIP_ATTRS:
            raise Unsupported(SKIP_ATTRS[k])
    if a.get('direction', 'ltr') != 'ltr':
        raise Unsupported('rtl')
    if 'display' in a:
        d = a['display']
        if d not in ('block', 'flex', 'grid', 'none'):
            raise Unsupported(f"display:{d}")
        out.append(f"Display = Display.{d.capitalize()}")
    if 'position' not in a:
        # Taffy 0.16's default is static, which GPUI never uses (its nodes are all relative or absolute).
        raise Unsupported('position:static')
    if 'position' in a:
        p = a['position']
        if p not in ('relative', 'absolute'):
            raise Unsupported(f"position:{p}")
        out.append(f"Position = Position.{p.capitalize()}")
    if a.get('box-sizing', 'border-box') != 'border-box':
        raise Unsupported('content-box')
    if 'overflow-x' in a or 'overflow-y' in a:
        ox = a.get('overflow-x', 'visible').capitalize()
        oy = a.get('overflow-y', 'visible').capitalize()
        out.append(f"Overflow = new Point<Overflow>(Overflow.{ox}, Overflow.{oy})")
    if 'scrollbar-width' in a:
        out.append(f"ScrollbarWidth = {fnum(a['scrollbar-width'])}")

    def size(prefix_w, prefix_h, name, ty):
        if prefix_w in a or prefix_h in a:
            for k in (prefix_w, prefix_h):
                if k in a and a[k].strip() in ('stretch', 'fit-content', 'min-content', 'max-content') or (
                        k in a and a[k].startswith('fit-content(')):
                    raise Unsupported('sizing-keyword')
            w = length_like(a[prefix_w], ty) if prefix_w in a else f"{ty}.Auto"
            h = length_like(a[prefix_h], ty) if prefix_h in a else f"{ty}.Auto"
            out.append(f"{name} = new Size<{ty}>({w}, {h})")

    size('width', 'height', 'Size', 'Dimension')
    size('min-width', 'min-height', 'MinSize', 'Dimension')
    size('max-width', 'max-height', 'MaxSize', 'Dimension')

    def rect(prefix, suffix, name, ty, default):
        keys = [f"{prefix}left{suffix}", f"{prefix}right{suffix}", f"{prefix}top{suffix}", f"{prefix}bottom{suffix}"]
        if any(k in a for k in keys):
            parts = [length_like(a[k], ty, ty != 'LengthPercentage') if k in a else default for k in keys]
            out.append(f"{name} = new Rect<{ty}>({', '.join(parts)})")

    rect('', '', 'Inset', 'LengthPercentageAuto', 'LengthPercentageAuto.Auto')
    rect('margin-', '', 'Margin', 'LengthPercentageAuto', 'LengthPercentageAuto.Zero')
    rect('padding-', '', 'Padding', 'LengthPercentage', 'LengthPercentage.Zero')
    rect('border-', '', 'Border', 'LengthPercentage', 'LengthPercentage.Zero')
    if 'column-gap' in a or 'row-gap' in a:
        w = length_like(a['column-gap'], 'LengthPercentage', False) if 'column-gap' in a else 'LengthPercentage.Zero'
        h = length_like(a['row-gap'], 'LengthPercentage', False) if 'row-gap' in a else 'LengthPercentage.Zero'
        out.append(f"Gap = new Size<LengthPercentage>({w}, {h})")
    if 'aspect-ratio' in a:
        out.append(f"AspectRatio = {fnum(a['aspect-ratio'])}")
    for attr, table, enum, prop in (
            ('align-items', ALIGN, 'AlignItems', 'AlignItems'),
            ('align-self', ALIGN, 'AlignSelf', 'AlignSelf'),
            ('justify-items', ALIGN, 'AlignItems', 'JustifyItems'),
            ('justify-self', ALIGN, 'AlignSelf', 'JustifySelf'),
            ('align-content', CONTENT, 'AlignContent', 'AlignContent'),
            ('justify-content', CONTENT, 'JustifyContent', 'JustifyContent')):
        if attr in a:
            v = align_of(a[attr], table, enum, attr)
            if v is not None:
                out.append(f"{prop} = {v}")
    if 'flex-direction' in a:
        fd = {'row': 'Row', 'column': 'Column', 'row-reverse': 'RowReverse', 'column-reverse': 'ColumnReverse'}
        out.append(f"FlexDirection = FlexDirection.{fd[a['flex-direction']]}")
    if 'flex-wrap' in a:
        fw = {'nowrap': 'NoWrap', 'wrap': 'Wrap', 'wrap-reverse': 'WrapReverse'}
        if a['flex-wrap'] not in fw:
            raise Unsupported('flex-balance')
        out.append(f"FlexWrap = FlexWrap.{fw[a['flex-wrap']]}")
    for attr, prop in (('flex-grow', 'FlexGrow'), ('flex-shrink', 'FlexShrink')):
        if attr in a:
            out.append(f"{prop} = {fnum(a[attr])}")
    if 'flex-basis' in a:
        v = a['flex-basis'].strip()
        if v in ('content', 'stretch', 'fit-content', 'min-content', 'max-content'):
            raise Unsupported('sizing-keyword')
        out.append(f"FlexBasis = {length_like(v, 'Dimension')}")
    if 'grid-auto-flow' in a:
        flows = {'row': 'Row', 'column': 'Column', 'row dense': 'RowDense', 'column dense': 'ColumnDense',
                 'dense': 'RowDense'}
        out.append(f"GridAutoFlow = GridAutoFlow.{flows[a['grid-auto-flow'].strip()]}")
    if 'grid-template-rows' in a:
        out.append(f"GridTemplateRows = {template_of(a['grid-template-rows'])}")
    if 'grid-template-columns' in a:
        out.append(f"GridTemplateColumns = {template_of(a['grid-template-columns'])}")
    if 'grid-auto-rows' in a:
        out.append(f"GridAutoRows = {auto_tracks_of(a['grid-auto-rows'])}")
    if 'grid-auto-columns' in a:
        out.append(f"GridAutoColumns = {auto_tracks_of(a['grid-auto-columns'])}")
    for axis in ('row', 'column'):
        s, e = f"grid-{axis}-start", f"grid-{axis}-end"
        if s in a or e in a:
            start = placement_of(a[s]) if s in a else 'GridPlacement.Auto'
            end = placement_of(a[e]) if e in a else 'GridPlacement.Auto'
            out.append(f"Grid{axis.capitalize()} = new Line<GridPlacement>({start}, {end})")
    if not out:
        return "new LayoutStyle()"
    return "new LayoutStyle { " + ", ".join(out) + " }"


def cs_string(s):
    out = '"'
    for c in s:
        if c == '"':
            out += '\\"'
        elif c == '\\':
            out += '\\\\'
        elif ord(c) > 126 or ord(c) < 32:
            out += f"\\u{ord(c):04x}"
        else:
            out += c
    return out + '"'


class Builder:
    def __init__(self):
        self.lines = []
        self.checks = []
        self.count = 0

    def build(self, el, exp, path):
        var = path
        kids = [c for c in el if isinstance(c.tag, str)]
        exp_kids = [c for c in exp if isinstance(c.tag, str)]
        if len(kids) != len(exp_kids):
            raise Unsupported('expectation-shape')
        style = style_of(el)
        if kids:
            names = []
            for i, (k, ek) in enumerate(zip(kids, exp_kids)):
                names.append(self.build(k, ek, f"{path}{i}"))
            self.lines.append(f"var {var} = tree.NewWithChildren({style}, [{', '.join(names)}]);")
        else:
            text = el.text.strip() if el.text is not None else None
            if text is None:
                self.lines.append(f"var {var} = tree.NewLeaf({style});")
            else:
                mode = 'Vertical' if 'vertical' in el.attrib.get('writing-mode', '') else 'Horizontal'
                self.lines.append(
                    f"var {var} = tree.NewLeafWithMeasure({style}, new AhemTextMeasure({cs_string(text)}, WritingMode.{mode}));")
        self.checks.append((var, exp))
        return var


def avail(v):
    v = v.strip()
    if v == 'max-content':
        return 'AvailableSpace.MaxContent'
    if v == 'min-content':
        return 'AvailableSpace.MinContent'
    m = re.fullmatch(r'(-?[\d.]+)px', v)
    if m:
        return f"AvailableSpace.Definite({fnum(m.group(1))})"
    raise Unsupported(f"viewport:{v}")


def translate(path):
    root = ET.parse(path).getroot()
    use_rounding = root.attrib.get('use-rounding', 'true') == 'true'
    viewport = root.find('viewport')
    inp = [c for c in root.find('input') if isinstance(c.tag, str)][0]
    exp = [c for c in root.find('expectations') if isinstance(c.tag, str)][0]
    b = Builder()
    b.build(inp, exp, 'node')
    lines = ["var tree = new LayoutTree();", "NodeLayout layout;"]
    if not use_rounding:
        lines.append("tree.UseRounding = false;")
    lines += b.lines
    w = avail(viewport.attrib.get('width', 'max-content'))
    h = avail(viewport.attrib.get('height', 'max-content'))
    lines.append(f"tree.ComputeLayout(node, new Size<AvailableSpace>({w}, {h}));")
    for var, e in sorted(b.checks, key=lambda c: (len(c[0]), c[0])):
        lines.append(f"layout = tree.GetLayout({var});")
        for attr, prop in (('width', 'Size.Width'), ('height', 'Size.Height'), ('x', 'Location.X'), ('y', 'Location.Y')):
            lines.append(f'Fixture.Check({fnum(e.attrib[attr])}, layout.{prop}, "{var}.{prop}");')
    return lines


def camel(s):
    return ''.join(p[:1].upper() + p[1:] for p in s.split('_'))


def main():
    total = 0
    skipped = {}
    for d in DIRS:
        methods = []
        for fname in sorted(os.listdir(os.path.join(SRC, d))):
            if not fname.endswith(SUFFIX + '.xml'):
                continue
            name = fname[:-len(SUFFIX + '.xml')]
            try:
                lines = translate(os.path.join(SRC, d, fname))
            except Unsupported as ex:
                key = str(ex).split(':')[0]
                skipped.setdefault(key, []).append(f"{d}/{name}")
                continue
            body = '\n'.join('        ' + l for l in lines)
            methods.append(f"    [Fact]\n    public void {name}()\n    {{\n{body}\n    }}\n")
            total += 1
        cls = camel(d) + 'FixtureTests'
        with open(os.path.join(OUT, f"{cls}.g.cs"), 'w') as f:
            f.write("// <auto-generated>\n// Translated from Taffy 0.16.1's XML fixture tests (taffy/tests/xml/"
                    f"{d}, border-box left-to-right variants) by tests/Gpui.Layout.Tests/Fixtures/gen_tests.py.\n"
                    "// </auto-generated>\n")
            f.write("#pragma warning disable\n\nnamespace Gpui.Layout.Tests.Fixtures;\n\n")
            f.write(f"public sealed class {cls}\n{{\n")
            f.write('\n'.join(methods))
            f.write("}\n")
    print("generated", total)
    for k, v in sorted(skipped.items(), key=lambda kv: -len(kv[1])):
        print(f"skipped {len(v):4} {k}: {', '.join(v[:3])}")


main()
