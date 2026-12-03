namespace Simulacrum.AI.Utilities
{
    /// <summary>
    /// Provides environment variable lookup across process, user, and machine scopes.
    /// </summary>
    public static class SystemUtil
    {
        /// <summary>
        /// Looks up an environment variable in process, user, then machine scope until a nonempty value is found.
        /// </summary>
        public static string? GetEnvironmentVariableValue(string variable)
        {
            string? value = Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrEmpty(value))
            {
                value = Environment.GetEnvironmentVariable(variable, EnvironmentVariableTarget.User);
                if (string.IsNullOrEmpty(value))
                {
                    value = Environment.GetEnvironmentVariable(variable, EnvironmentVariableTarget.Machine);
                }
            }

            return value;
        }
    }
}
