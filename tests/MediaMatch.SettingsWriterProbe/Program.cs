using MediaMatch.Core.Configuration;
using MediaMatch.Infrastructure.Persistence;

// Stands in for a helper tool in HelperToolRunnerTests.
if (args is ["tool", ..])
    return await RunToolAsync(args[1..]);

if (args.Length != 3)
    return 2;

var settingsDirectory = args[0];
var startGate = args[1];
var writerId = args[2];

while (!File.Exists(startGate))
    await Task.Delay(10);

using var repository = new SettingsRepository(new PassthroughEncryption(), settingsDirectory);
await repository.UpdateAsync(settings =>
{
    Thread.Sleep(30);
    for (var index = 0; index < 8; index++)
    {
        settings.Plex.LibrarySectionIds.Add($"{writerId}-{index}");
    }
});

return 0;

static async Task<int> RunToolAsync(string[] args)
{
    switch (args[0])
    {
        case "echo":
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(args[1..]));
            Console.Error.WriteLine(Environment.GetEnvironmentVariable("HELPER_TOOL_TEST"));
            return 3;
        case "flood":
            var line = new string('x', 1023);
            for (var index = 0; index < 2048; index++)
            {
                Console.Out.WriteLine(line);
                Console.Error.WriteLine(line);
            }
            return 0;
        case "hang":
            await File.WriteAllTextAsync(args[1], Environment.ProcessId.ToString());
            await Task.Delay(Timeout.InfiniteTimeSpan);
            return 0;
        default:
            return 2;
    }
}

internal sealed class PassthroughEncryption : ISettingsEncryption
{
    public string Encrypt(string plainText) => plainText;

    public string Decrypt(string cipherText) => cipherText;

    public bool IsEncrypted(string value) => false;
}
