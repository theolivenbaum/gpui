// The element inspector and frame profiler (GPUI's `inspector` and `profiler` features). GPUI ships no inspector
// UI of its own (Zed's lives in its `inspector_ui` crate); this example registers a small one.
using Gpui.Examples.InspectorDemo;

ExampleApp.Run(args, InspectorExample.Launch);
