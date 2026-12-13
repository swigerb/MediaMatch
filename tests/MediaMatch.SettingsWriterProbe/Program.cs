using MediaMatch.Core.Configuration;
using MediaMatch.Infrastructure.Persistence;

if (args.Length != 3)
    return 2;

var settingsDirectory = args[0];
var startGate = args[1];
var writerId = args[2];

while (!File.Exists(startGate))
    await Task.Delay(10);

using var repository = new SettingsRepository(new PassthroughEncryption(), settingsDirectory);
for (var index = 0; index < 8; index++)
{
    var value = $"{writerId}-{index}";
    await repository.UpdateAsync(settings =>
    {
        Thread.Sleep(30);
        settings.Plex.LibrarySectionIds.Add(value);
    });
}

return 0;

internal sealed class PassthroughEncryption : ISettingsEncryption
{
    public string Encrypt(string plainText) => plainText;

    public string Decrypt(string cipherText) => cipherText;

    public bool IsEncrypted(string value) => false;
}
