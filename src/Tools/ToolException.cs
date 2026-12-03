namespace Simulacrum.AI
{
    /// <summary>
    /// Represents an error raised by an AI tool.
    /// </summary>
    public class ToolException : Exception
    {
        /// <summary>
        /// Initializes a new instance with the tool name and an optional error message.
        /// </summary>
        public ToolException(string toolName, string? message)
            : base(message ?? "Tool error occured.")
        {
            this.ToolName = toolName;
        }

        /// <summary>
        /// Initializes a new instance with the tool name, error message, and underlying exception.
        /// </summary>
        public ToolException(string toolName, string? message, Exception? innerException)
            : base(message, innerException)
        {
            this.ToolName = toolName;
        }

        /// <summary>
        /// Gets the name of the tool that raised the error.
        /// </summary>
        public string ToolName { get; }
    }
}
