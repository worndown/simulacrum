using System;

namespace Simulacrum.AI.Web
{
    /// <summary>
    /// Represents an error raised by a web tool.
    /// </summary>
    public class WebToolException : ToolException
    {
        /// <summary>
        /// Initializes a new instance with the web tool name and an optional error message.
        /// </summary>
        public WebToolException(string toolName, string? message)
            : base(toolName, message)
        {
        }

        /// <summary>
        /// Initializes a new instance with the web tool name, error message, and underlying exception.
        /// </summary>
        public WebToolException(string toolName, string? message, Exception? innerException)
            : base(toolName, message, innerException)
        {
        }
    }
}
