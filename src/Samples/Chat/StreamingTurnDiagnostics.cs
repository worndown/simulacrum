using System.Text;
using Microsoft.Extensions.AI;
using Simulacrum.AI.Core;

namespace Chat;

internal sealed class StreamingTurnDiagnostics
{
    private readonly StringBuilder reasoningBuilder = new();
    private readonly StringBuilder textBuilder = new();

    public string Text => this.textBuilder.ToString();

    public string Reasoning => this.reasoningBuilder.ToString();

    public UsageDetails? Usage { get; private set; }

    public ChatFinishReason? FinishReason { get; private set; }

    public string? ModelId { get; private set; }

    public string? ResponseId { get; private set; }

    public DateTimeOffset? CreatedAt { get; private set; }

    public bool HasVisibleText => this.textBuilder.Length > 0;

    public void Add(ChatResponseUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);

        this.ModelId ??= update.ModelId;
        this.ResponseId ??= update.ResponseId;
        this.CreatedAt ??= update.CreatedAt;
        this.FinishReason ??= update.FinishReason;

        foreach (AIContent content in update.Contents)
        {
            switch (content)
            {
                case TextContent text:
                    this.textBuilder.Append(text.Text);
                    break;

                case TextReasoningContent reasoning:
                    this.reasoningBuilder.Append(reasoning.Text);
                    break;

                case UsageContent usage:
                    this.Usage = usage.Details;
                    break;
            }
        }
    }

    public void Add(ChatMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (!string.IsNullOrWhiteSpace(message.Text) && this.textBuilder.Length == 0)
        {
            this.textBuilder.Append(message.Text);
        }

        if (!string.IsNullOrWhiteSpace(message.ReasoningText) && this.reasoningBuilder.Length == 0)
        {
            this.reasoningBuilder.Append(message.ReasoningText);
        }
    }
}