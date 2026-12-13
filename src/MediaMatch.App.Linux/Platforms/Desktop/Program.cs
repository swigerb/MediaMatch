using Uno.UI.Hosting;

namespace MediaMatch.App.Linux;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var host = UnoPlatformHostBuilder.Create()
            .App(() => new App())
            .UseX11()
            .UseLinuxFrameBuffer()
            .Build();

        host.Run();
    }
}
