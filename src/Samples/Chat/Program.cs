namespace Chat;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        return await ChatApplication.RunAsync(args).ConfigureAwait(false);
    }
}
