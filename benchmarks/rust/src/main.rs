//! Rust side of the GPUI port benchmarks. Mirrors benchmarks/Gpui.Benchmarks/Program.cs:
//! same workloads, same harness (warm up, then the median of timed batches).
use std::{borrow::Cow, sync::Arc, time::{Duration, Instant}};

use gpui::{
    div, prelude::*, px, rgb, size, Context, Entity, Font, StyleRefinement, FontRun, GlyphId, IntoElement, PlatformTextSystem,
    Render, RenderGlyphParams, Window, TestAppContext, point,
};
use gpui_renderer_wgpu::CosmicTextSystem;

const WARMUP: Duration = Duration::from_millis(500);
const SAMPLES: usize = 25;
const SAMPLE_TIME: Duration = Duration::from_millis(80);

fn bench(name: &str, mut f: impl FnMut()) {
    let start = Instant::now();
    let mut warm_iters = 0u64;
    while start.elapsed() < WARMUP {
        f();
        warm_iters += 1;
    }
    let per_iter = WARMUP.as_secs_f64() / warm_iters.max(1) as f64;
    let batch = ((SAMPLE_TIME.as_secs_f64() / per_iter).ceil() as u64).max(1);
    let mut samples = Vec::with_capacity(SAMPLES);
    for _ in 0..SAMPLES {
        let t = Instant::now();
        for _ in 0..batch {
            f();
        }
        samples.push(t.elapsed().as_nanos() as f64 / batch as f64);
    }
    samples.sort_by(|a, b| a.partial_cmp(b).unwrap());
    let median = samples[SAMPLES / 2];
    let min = samples[0];
    println!("{{\"name\":\"{name}\",\"median_ns\":{median:.1},\"min_ns\":{min:.1}}}");
}

// ---- Layout -------------------------------------------------------------------------------

/// FNV-1a over every node's location and size in depth-first order, and the node count:
/// GPUI_BENCH_CHECK compares this with the C# side to check that both compute the same layout.
fn layout_digest(tree: &taffy::TaffyTree<()>, root: taffy::NodeId) -> (u64, usize) {
    fn visit(tree: &taffy::TaffyTree<()>, node: taffy::NodeId, hash: &mut u64, count: &mut usize) {
        let layout = tree.layout(node).unwrap();
        for value in [layout.location.x, layout.location.y, layout.size.width, layout.size.height] {
            for byte in value.to_bits().to_le_bytes() {
                *hash = (*hash ^ byte as u64).wrapping_mul(0x100000001b3);
            }
        }
        *count += 1;
        for child in tree.children(node).unwrap() {
            visit(tree, child, hash, count);
        }
    }
    let (mut hash, mut count) = (0xcbf29ce484222325u64, 0usize);
    visit(tree, root, &mut hash, &mut count);
    (hash, count)
}

fn layout_grid(tree: &mut taffy::TaffyTree<()>, rows: usize, cols: usize) {
    use taffy::prelude::*;
    tree.clear();
    let mut row_nodes = Vec::with_capacity(rows);
    for _ in 0..rows {
        let mut cells = Vec::with_capacity(cols);
        for c in 0..cols {
            let style = Style {
                size: Size { width: length(20.0), height: length(20.0) },
                flex_grow: if c % 2 == 0 { 1.0 } else { 0.0 },
                margin: Rect { left: length(2.0), right: length(2.0), top: zero(), bottom: zero() },
                ..Default::default()
            };
            cells.push(tree.new_leaf(style).unwrap());
        }
        let row = Style {
            display: Display::Flex,
            flex_direction: FlexDirection::Row,
            align_items: AlignItems::CENTER,
            gap: Size { width: length(4.0), height: zero() },
            padding: Rect { left: length(4.0), right: length(4.0), top: length(2.0), bottom: length(2.0) },
            ..Default::default()
        };
        row_nodes.push(tree.new_with_children(row, &cells).unwrap());
    }
    let root = Style {
        display: Display::Flex,
        flex_direction: FlexDirection::Column,
        size: Size { width: length(1200.0), height: auto() },
        ..Default::default()
    };
    let root = tree.new_with_children(root, &row_nodes).unwrap();
    tree.compute_layout(root, Size { width: AvailableSpace::Definite(1200.0), height: AvailableSpace::MaxContent }).unwrap();
    std::hint::black_box(tree.layout(root).unwrap().size);
    if std::env::var("GPUI_BENCH_CHECK").is_ok() {
        eprintln!("grid root {:?} digest {:x?}", tree.layout(root).unwrap().size, layout_digest(tree, root));
    }
}

fn layout_nested(tree: &mut taffy::TaffyTree<()>, depth: usize, breadth: usize) {
    layout_nested_sized(tree, depth, breadth, false);
}

fn layout_nested_sized(tree: &mut taffy::TaffyTree<()>, depth: usize, breadth: usize, sized: bool) {
    use taffy::prelude::*;
    fn build(tree: &mut TaffyTree<()>, depth: usize, breadth: usize) -> NodeId {
        if depth == 0 {
            return tree.new_leaf(Style { size: Size { width: length(10.0), height: length(10.0) }, ..Default::default() }).unwrap();
        }
        let children: Vec<_> = (0..breadth).map(|_| build(tree, depth - 1, breadth)).collect();
        let style = Style {
            display: Display::Flex,
            flex_direction: if depth % 2 == 0 { FlexDirection::Row } else { FlexDirection::Column },
            flex_wrap: FlexWrap::Wrap,
            padding: Rect { left: length(1.0), right: length(1.0), top: length(1.0), bottom: length(1.0) },
            justify_content: JustifyContent::SPACE_BETWEEN,
            ..Default::default()
        };
        tree.new_with_children(style, &children).unwrap()
    }
    tree.clear();
    let root = build(tree, depth, breadth);
    if sized {
        let mut style = tree.style(root).unwrap().clone();
        style.size = taffy::Size { width: taffy::style_helpers::length(800.0), height: taffy::style_helpers::length(600.0) };
        tree.set_style(root, style).unwrap();
    }
    tree.compute_layout(root, Size { width: AvailableSpace::Definite(800.0), height: AvailableSpace::Definite(600.0) }).unwrap();
    std::hint::black_box(tree.layout(root).unwrap().size);
    if std::env::var("GPUI_BENCH_CHECK").is_ok() {
        let kids = tree.children(root).unwrap();
        let (a, b) = (tree.layout(kids[0]).unwrap(), tree.layout(kids[1]).unwrap());
        eprintln!("nested(sized={sized}) root {:?} first {:?} {:?} second {:?} {:?}", tree.layout(root).unwrap().size, a.location, a.size, b.location, b.size);
        eprintln!("nested(sized={sized}) digest {:x?}", layout_digest(tree, root));
    }
}

// ---- Frames -------------------------------------------------------------------------------

struct Boxes {
    count: usize,
}

impl Render for Boxes {
    fn render(&mut self, _window: &mut Window, _cx: &mut Context<Self>) -> impl IntoElement {
        div().flex().flex_wrap().gap_1().p_2().size_full().bg(rgb(0xf0f0f0)).children((0..self.count).map(|i| {
            div()
                .size(px(24.))
                .bg(rgb(0x3366cc + (i as u32 % 64)))
                .border_1()
                .border_color(rgb(0x000000))
                .rounded_sm()
        }))
    }
}

struct Labels {
    count: usize,
}

impl Render for Labels {
    fn render(&mut self, _window: &mut Window, _cx: &mut Context<Self>) -> impl IntoElement {
        div().flex().flex_col().size_full().font_family("IBM Plex Sans").text_size(px(14.)).children((0..self.count).map(|i| {
            div().flex().gap_2().child(format!("Row {i}")).child("The quick brown fox jumps over the lazy dog.")
        }))
    }
}

struct LabelRow {
    index: usize,
}

impl Render for LabelRow {
    fn render(&mut self, _window: &mut Window, _cx: &mut Context<Self>) -> impl IntoElement {
        div().flex().gap_2().child(format!("Row {}", self.index)).child("The quick brown fox jumps over the lazy dog.")
    }
}

/// The rows of `Labels` as cached views: the root re-renders, every row replays its last frame.
struct CachedLabels {
    rows: Vec<Entity<LabelRow>>,
}

impl Render for CachedLabels {
    fn render(&mut self, _window: &mut Window, _cx: &mut Context<Self>) -> impl IntoElement {
        div().flex().flex_col().size_full().font_family("IBM Plex Sans").text_size(px(14.)).children(
            self.rows.iter().map(|row| row.clone().cached(StyleRefinement::default().w_full().h(px(23.)).flex_shrink_0())),
        )
    }
}

fn frame_bench<V: Render + 'static>(name: &str, text_system: Arc<dyn PlatformTextSystem>, make: impl FnOnce() -> V + 'static) {
    let mut cx = TestAppContext::builder().with_seed(0).with_text_system(text_system).build();
    cx.update(|cx| cx.disable_accessibility());
    let window = cx.add_window(move |_, _| make());
    let view = window.root(&mut cx).unwrap();
    cx.run_until_parked();
    bench(name, || {
        // Notifying the root view schedules a frame; the next display tick draws it (as in the C# port).
        cx.update(|cx| view.update(cx, |_, cx| cx.notify()));
        assert!(cx.run_frame(), "notify scheduled no frame");
    });
}

fn main() {
    let plex: &'static [u8] = include_bytes!("../../../.references/gpui/assets/fonts/ibm-plex-sans/IBMPlexSans-Regular.ttf");
    let lilex: &'static [u8] = include_bytes!("../../../.references/gpui/assets/fonts/lilex/Lilex-Regular.ttf");

    let mut tree = taffy::TaffyTree::<()>::new();
    tree.disable_rounding();
    if std::env::var("GPUI_BENCH_CHECK").is_ok() {
        layout_grid(&mut tree, 100, 10);
        layout_nested(&mut tree, 5, 4);
        layout_nested_sized(&mut tree, 5, 4, true);
        return;
    }
    bench("layout/flex_grid_100x10", || layout_grid(&mut tree, 100, 10));
    bench("layout/nested_wrap_d5_b4", || layout_nested(&mut tree, 5, 4));

    let text: Arc<CosmicTextSystem> = Arc::new(CosmicTextSystem::new_without_system_fonts("IBM Plex Sans"));
    text.add_fonts(vec![Cow::Borrowed(plex), Cow::Borrowed(lilex)]).unwrap();
    let plex_id = text.font_id(&Font { family: "IBM Plex Sans".into(), ..gpui::font("IBM Plex Sans") }).unwrap();
    let lilex_id = text.font_id(&gpui::font("Lilex")).unwrap();

    let sentence = "The quick brown fox jumps over the lazy dog while GPUI renders 120 frames/second.";
    bench("text/layout_line_latin_80", || {
        std::hint::black_box(text.layout_line(sentence, px(16.), &[FontRun { len: sentence.len(), font_id: plex_id }]));
    });
    let code = "fn main() { let x = a => b != c === d -> e <= f >= g; x |> y :: z }";
    bench("text/layout_line_code_ligatures", || {
        std::hint::black_box(text.layout_line(code, px(14.), &[FontRun { len: code.len(), font_id: lilex_id }]));
    });
    let glyph = text.glyph_for_char(plex_id, 'g').unwrap();
    let params = RenderGlyphParams {
        font_id: plex_id,
        glyph_id: GlyphId(glyph.0),
        font_size: px(16.),
        subpixel_variant: point(0, 0),
        scale_factor: 2.0,
        is_emoji: false,
        subpixel_rendering: false,
        dilation: 0,
    };
    bench("text/rasterize_glyph_16px_2x", || {
        let bounds = text.glyph_raster_bounds(&params).unwrap();
        std::hint::black_box(text.rasterize_glyph(&params, bounds).unwrap());
    });

    frame_bench("frame/boxes_1000", text.clone(), || Boxes { count: 1000 });
    frame_bench("frame/labels_200", text.clone(), || Labels { count: 200 });
    {
        let mut cx = TestAppContext::builder().with_seed(0).with_text_system(text.clone()).build();
        cx.update(|cx| cx.disable_accessibility());
        let window = cx.add_window(|_, cx| CachedLabels {
            rows: (0..200).map(|index| cx.new(|_| LabelRow { index })).collect(),
        });
        let view = window.root(&mut cx).unwrap();
        cx.run_until_parked();
        bench("frame/labels_200_cached", || {
            cx.update(|cx| view.update(cx, |_, cx| cx.notify()));
            assert!(cx.run_frame(), "notify scheduled no frame");
        });
    }
    let _ = size(px(1.), px(1.));
}
