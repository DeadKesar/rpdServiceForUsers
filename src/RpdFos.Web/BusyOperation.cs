namespace RpdFos.Web;

/// <summary>На время запроса хранит подпись индикатора и блокирует повторное действие.</summary>
internal sealed class BusyOperation
{
    public string? Message { get; private set; }
    public bool Active => Message is not null;

    public async Task RunAsync(string message, Func<Task> run)
    {
        if (Active) return;
        Message = message;
        try
        {
            await run();
        }
        finally
        {
            Message = null;
        }
    }
}
