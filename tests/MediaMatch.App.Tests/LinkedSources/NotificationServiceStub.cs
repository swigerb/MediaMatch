namespace MediaMatch.App.Services;

public sealed class NotificationService
{
    public List<string> PublishedMessages { get; } = [];

    public int ClearCount { get; private set; }

    public void ShowSuccess(string message) => PublishedMessages.Add(message);

    public void ShowWarning(string message) => PublishedMessages.Add(message);

    public void ShowError(string message) => PublishedMessages.Add(message);

    public void ShowInfo(string message) => PublishedMessages.Add(message);

    public void Clear() => ClearCount++;
}
