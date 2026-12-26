global using Gpui;
global using Gpui.Platform.Linux.Tests.Infrastructure;
global using static Gpui.Units;
global using static Gpui.ColorFunctions;
global using static Gpui.Elements;

// Each test class owns an Xvfb server, so classes can run in parallel; tests within a class are sequential.
