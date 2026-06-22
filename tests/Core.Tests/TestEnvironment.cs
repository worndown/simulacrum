using System.Runtime.CompilerServices;
using Simulacrum.AI.Utilities;

namespace Simulacrum.AI.Tests
{
    /// <summary>
    /// Loads integration-test secrets (provider API keys and endpoint URLs) from a
    /// gitignored <c>.env</c> file into process-scoped environment variables.
    ///
    /// This lets the integration tests keep using the parameterless
    /// <see cref="AIProviderFactory.CreateProvider(Provider)"/> overload, which reads
    /// credentials from environment variables, without storing any secret in Git.
    ///
    /// Real environment variables always win: a value already present in the Process,
    /// User, or Machine scope is never overwritten. Locally the <c>.env</c> file fills
    /// in the gaps; in CI the values are supplied as environment variables (e.g. from
    /// GitHub Actions secrets) and the file is simply absent.
    ///
    /// The variables are set with the Process target, so they are non-persistent and
    /// disappear when the test host exits.
    /// </summary>
    internal static class TestEnvironment
    {
        private const string EnvFileName = ".env";

        /// <summary>
        /// Optional override pointing at an explicit .env file path.
        /// </summary>
        private const string EnvFilePathVariable = "SIMULACRUM_TEST_ENV_FILE";

        /// <summary>
        /// Runs once, before any other code in this test assembly, to populate the
        /// environment from the local <c>.env</c> file.
        /// </summary>
        [ModuleInitializer]
        internal static void Initialize()
        {
            string? path = FindEnvFile();
            if (path is null)
            {
                return;
            }

            foreach (string rawLine in File.ReadLines(path))
            {
                if (!TryParseLine(rawLine, out string key, out string value))
                {
                    continue;
                }

                // A real environment variable (set by the developer or CI) takes
                // precedence over the file, so never overwrite an existing value.
                if (!string.IsNullOrEmpty(SystemUtil.GetEnvironmentVariableValue(key)))
                {
                    continue;
                }

                Environment.SetEnvironmentVariable(key, value);
            }
        }

        /// <summary>
        /// Locates the <c>.env</c> file, honoring an explicit override and otherwise
        /// walking up from the test output directory toward the repository root.
        /// </summary>
        /// <returns>The full path to the file, or <c>null</c> when none is found.</returns>
        private static string? FindEnvFile()
        {
            string? overridePath = Environment.GetEnvironmentVariable(EnvFilePathVariable);
            if (!string.IsNullOrEmpty(overridePath) && File.Exists(overridePath))
            {
                return overridePath;
            }

            DirectoryInfo? directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null)
            {
                string candidate = Path.Combine(directory.FullName, EnvFileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }

            return null;
        }

        /// <summary>
        /// Parses a single <c>KEY=VALUE</c> line, skipping blanks and comments and
        /// trimming an optional <c>export</c> prefix and surrounding quotes.
        /// </summary>
        /// <param name="rawLine">The raw line read from the file.</param>
        /// <param name="key">The parsed variable name.</param>
        /// <param name="value">The parsed variable value.</param>
        /// <returns><c>true</c> when the line yields a usable key/value pair.</returns>
        private static bool TryParseLine(string rawLine, out string key, out string value)
        {
            key = string.Empty;
            value = string.Empty;

            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#')
            {
                return false;
            }

            if (line.StartsWith("export ", StringComparison.Ordinal))
            {
                line = line.Substring("export ".Length).TrimStart();
            }

            int separator = line.IndexOf('=');
            if (separator <= 0)
            {
                return false;
            }

            key = line.Substring(0, separator).Trim();
            value = Unquote(line.Substring(separator + 1).Trim());
            return key.Length > 0;
        }

        /// <summary>
        /// Removes a single pair of matching surrounding single or double quotes.
        /// </summary>
        /// <param name="value">The raw value.</param>
        /// <returns>The unquoted value.</returns>
        private static string Unquote(string value)
        {
            if (value.Length >= 2 &&
                ((value[0] == '"' && value[^1] == '"') ||
                 (value[0] == '\'' && value[^1] == '\'')))
            {
                return value.Substring(1, value.Length - 2);
            }

            return value;
        }
    }
}
