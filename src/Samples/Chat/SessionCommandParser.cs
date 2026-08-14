namespace Chat;

internal enum SessionCommandKind
{
    UserMessage,
    Help,
    New,
    History,
    Config,
    Exit,
    Unknown
}

internal readonly record struct SessionInput(
    SessionCommandKind Kind,
    string? Value)
{
    public static SessionInput FromUserMessage(string text) => new(SessionCommandKind.UserMessage, text);
}

internal static class SessionCommandParser
{
    public static SessionInput Parse(string? input)
    {
        string trimmed = input?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return SessionInput.FromUserMessage(string.Empty);
        }

        if (!trimmed.StartsWith('/'))
        {
            return SessionInput.FromUserMessage(trimmed);
        }

        return trimmed.ToLowerInvariant() switch
        {
            "/help" => new SessionInput(SessionCommandKind.Help, null),
            "/new" => new SessionInput(SessionCommandKind.New, null),
            "/history" => new SessionInput(SessionCommandKind.History, null),
            "/config" => new SessionInput(SessionCommandKind.Config, null),
            "/exit" or "/quit" => new SessionInput(SessionCommandKind.Exit, null),
            _ => new SessionInput(SessionCommandKind.Unknown, trimmed)
        };
    }
}
