namespace Simulacrum.AI
{
    public class ToolException : Exception
    {
        public ToolException(string toolName, string? message)
            : base(message ?? "Tool error occured.")
        {
            this.ToolName = toolName;
        }

        public ToolException(string toolName, string? message, Exception? innerException)
            : base(message, innerException)
        {
            this.ToolName = toolName;
        }

        public string ToolName { get; }
    }
}
