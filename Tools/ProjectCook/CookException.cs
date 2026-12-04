namespace SharpEngine.ProjectCook;

internal sealed class CookException : Exception
{
    public CookException(string Code, string Message, Exception? Inner = null)
        : base($"{Code}: {Message}", Inner)
    {
        this.Code = Code;
    }

    public string Code
    {
        get;
    }
}
