using System;

namespace Simulacrum.AI.Web
{
    public class WebToolException : ToolException
    {
        public WebToolException(string toolName, string? message)
            : base(toolName, message)
        {
        }

        public WebToolException(string toolName, string? message, Exception? innerException)
            : base(toolName, message, innerException)
        {
        }
    }
}
