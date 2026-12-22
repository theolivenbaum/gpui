namespace Gpui.Samples.Paint;

public static class Program
{
    public static void Main(string[] args) => SampleApp.Run(args, cx => PaintApp.Launch(cx, args));
}
