namespace Simulacrum.AI.Utilities
{
    public static class SystemUtil
    {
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
