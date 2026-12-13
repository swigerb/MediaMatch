using MediaMatch.Application.Services;
using MediaMatch.Core.Enums;
using MediaMatch.Core.Models;
using MediaMatch.Core.Services;

if (args.Length != 7)
    return 2;

var journalPath = args[0];
var source = args[1];
var destination = args[2];
var sessionId = Guid.Parse(args[3]);
var ready = args[4];
var proceed = args[5];
var mutated = args[6];
var owner = new UndoService(new PhysicalFileSystem(), journalPath: journalPath);
await ((IUndoJournalService)owner).RecordPendingAsync(
    new UndoEntry(
        source,
        destination,
        DateTimeOffset.UtcNow,
        MediaType.Movie,
        Action: RenameAction.Move),
    sessionId);
await File.WriteAllTextAsync(ready, "ready");

while (!File.Exists(proceed))
    await Task.Delay(10);

File.Move(source, destination);
await File.WriteAllTextAsync(mutated, "mutated");
await Task.Delay(Timeout.InfiniteTimeSpan);
return 0;
