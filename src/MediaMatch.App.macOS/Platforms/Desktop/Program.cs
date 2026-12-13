using Uno.UI.Hosting;

namespace MediaMatch.App.macOS;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var host = UnoPlatformHostBuilder.Create()
            .App(() => new App())
            .UseMacOS()
            .Build();

        host.Run();
    }
}
