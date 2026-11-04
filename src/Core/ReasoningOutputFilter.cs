using Microsoft.Extensions.AI;

namespace Simulacrum.AI;

internal static class ReasoningOutputFilter
{
    /// <summary>Hides visible reasoning while retaining data needed to replay the response.</summary>
    public static void Apply(IList<AIContent> contents, bool suppress)
    {
        if (!suppress)
        {
            return;
        }

        for (int i = contents.Count - 1; i >= 0; i--)
        {
            if (contents[i] is TextReasoningContent reasoning)
            {
                if (reasoning.ProtectedData is null && reasoning.RawRepresentation is null)
                {
                    contents.RemoveAt(i);
                }
                else
                {
                    reasoning.Text = null;
                }
            }
        }
    }
}
