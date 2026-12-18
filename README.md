# GPUI for .NET

A work-in-progress port of [GPUI](https://github.com/zed-industries/gpui) — the UI framework behind
[Zed](https://zed.dev) — from Rust to pure C# on .NET 11, for Windows, Linux and macOS.

```csharp
using Gpui;
using Gpui.Platform;
using static Gpui.ColorFunctions;
using static Gpui.Elements;
using static Gpui.Units;

Application.Create().Run(cx =>
    cx.OpenWindow(new WindowOptions(), (_, app) => app.New(() => new Hello())));

sealed class Hello : IRender<Hello>
{
    public IIntoElement Render(Window window, Context<Hello> cx) =>
        Div().Flex().Size(Px(300)).JustifyCenter().ItemsCenter()
             .Bg(Rgb(0x505050)).TextColor(White()).TextXl()
             .Child("Hello, World!");
}
```

- **Pure C#:** no native dependencies beyond the OS's own libraries (libX11, user32/gdi32, AppKit).
  Fonts are parsed, shaped and rasterized in C#; frames are rendered by a SIMD software renderer
  (GPU renderers are planned).
- **Same model as GPUI:** entities, contexts, views that render element trees every frame,
  flexbox layout (a port of Taffy), Tailwind-style styling, actions and key bindings.

See [CLAUDE.md](CLAUDE.md) for layout, build commands and conventions, and [TODO.md](TODO.md) for
status. The original Rust sources are kept in [`.references/gpui`](.references/gpui).

```sh
dotnet build Gpui.slnx
dotnet test --solution Gpui.slnx
dotnet run --project examples/HelloWorld
dotnet run --project examples/HelloWorld -- --screenshot hello.png   # headless
```

Licensed under Apache-2.0, like GPUI.
