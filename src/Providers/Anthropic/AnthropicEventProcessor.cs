using System.Diagnostics.Contracts;
using System.Text;
using Anthropic.Models.Messages;
using DocumentFormat.OpenXml.Office.PowerPoint.Y2021.M06.Main;

namespace Simulacrum.AI.Providers
{
    /// <summary>
    /// Processes streaming events from Anthropic API responses and builds content blocks.
    /// </summary>
    internal class AnthropicEventProcessor
    {
        private TextBlock? textBlock;
        private ThinkingBlock? thinkingBlock;
        private readonly RedactedThinkingBlock? redactedThinkingBlock;
        private readonly ToolUseBlock? toolUseBlock;
        private readonly ServerToolUseBlock? serverToolUseBlock;
        private readonly WebSearchToolResultBlock? webSearchToolResultBlock;

        private List<TextCitation>? citations;

        private readonly StringBuilder contentBuilder = new StringBuilder();
        private readonly StringBuilder signatureBuilder = new StringBuilder();

        /// <summary>
        /// Initializes a new instance of the <see cref="AnthropicEventProcessor"/> class.
        /// </summary>
        /// <param name="startEvent">The content block start event containing the initial block information.</param>
        public AnthropicEventProcessor(RawContentBlockStartEvent startEvent)
        {
            this.BlockIndex = startEvent.Index;

            if (startEvent.ContentBlock.TryPickText(out this.textBlock))
            {
            }
            else if (startEvent.ContentBlock.TryPickThinking(out this.thinkingBlock))
            {
            }
            else if (startEvent.ContentBlock.TryPickRedactedThinking(out this.redactedThinkingBlock))
            {
            }
            else if (startEvent.ContentBlock.TryPickToolUse(out this.toolUseBlock))
            {
            }
            else if (startEvent.ContentBlock.TryPickServerToolUse(out this.serverToolUseBlock))
            {
            }
            else if (startEvent.ContentBlock.TryPickWebSearchToolResult(out this.webSearchToolResultBlock))
            {
            }
        }

        /// <summary>
        /// Gets the index of the content block in the message.
        /// </summary>
        public long BlockIndex { get; }

        public string Content => this.contentBuilder.ToString();
        public string Signature => this.signatureBuilder.ToString();

        /// <summary>
        /// Gets the text block if this processor is handling a text content block.
        /// </summary>
        public TextBlock? TextBlock => this.textBlock;

        /// <summary>
        /// Gets the thinking block if this processor is handling a thinking content block.
        /// </summary>
        public ThinkingBlock? ThinkingBlock => this.thinkingBlock;

        /// <summary>
        /// Gets the redacted thinking block if this processor is handling a redacted thinking content block.
        /// </summary>
        public RedactedThinkingBlock? RedactedThinkingBlock => this.redactedThinkingBlock;

        /// <summary>
        /// Gets the tool use block if this processor is handling a tool use content block.
        /// </summary>
        public ToolUseBlock? ToolUseBlock => this.toolUseBlock;

        /// <summary>
        /// Gets the server tool use block if this processor is handling a server tool use content block.
        /// </summary>
        public ServerToolUseBlock? ServerToolUseBlock => this.serverToolUseBlock;

        /// <summary>
        /// Gets the web search tool result block if this processor is handling a web search result content block.
        /// </summary>
        public WebSearchToolResultBlock? WebSearchToolResultBlock => this.webSearchToolResultBlock;

        /// <summary>
        /// Gets the thinking signature message for including encrypted reasoning in conversation history.
        /// </summary>
        public MessageParam? ThinkingSignatureMessage => this.GetThinkingSignatureMessage();

        /// <summary>
        /// Gets the tool use message for including tool invocations in conversation history.
        /// </summary>
        public MessageParam? ToolUseMessage => this.GetToolUseMessage();

        /// <summary>
        /// Processes a content block delta event and returns the text delta to display.
        /// </summary>
        /// <param name="deltaEvent">The delta event containing incremental content updates.</param>
        /// <returns>The text content from the delta event, or an empty string if no displayable text is available.</returns>
        public string ProcessBlockDelta(RawContentBlockDeltaEvent deltaEvent)
        {
            if (deltaEvent.Delta.TryPickText(out TextDelta? textDelta))
            {
                this.contentBuilder.Append(textDelta.Text);
                return textDelta.Text;
            }

            if (deltaEvent.Delta.TryPickThinking(out ThinkingDelta? thinkingDelta))
            {
                this.contentBuilder.Append(thinkingDelta.Thinking);
                return thinkingDelta.Thinking;
            }

            if (deltaEvent.Delta.TryPickSignature(out SignatureDelta? signatureDelta))
            {
                this.signatureBuilder.Append(signatureDelta.Signature);
                return string.Empty;
            }

            if (deltaEvent.Delta.TryPickInputJson(out InputJsonDelta? jsonDelta))
            {
                this.contentBuilder.Append(jsonDelta.PartialJson);
                return jsonDelta.PartialJson;
            }

            if (deltaEvent.Delta.TryPickCitations(out CitationsDelta? citationsDelta))
            {
                Contract.Assert(this.textBlock is not null);

                this.citations = this.textBlock.Citations?.ToList() ?? new List<TextCitation>();

                if (citationsDelta.Citation.TryPickCitationsWebSearchResultLocation(out CitationsWebSearchResultLocation? webSearch))
                {
                    this.citations.Add(new TextCitation(webSearch));
                }
                else if (citationsDelta.Citation.TryPickCitationsSearchResultLocation(out CitationsSearchResultLocation? search))
                {
                    this.citations.Add(new TextCitation(search));
                }
                else if (citationsDelta.Citation.TryPickCharLocation(out CitationCharLocation? charLocation))
                {
                    this.citations.Add(new TextCitation(charLocation));
                }
                else if (citationsDelta.Citation.TryPickContentBlockLocation(out CitationContentBlockLocation? blockLocation))
                {
                    this.citations.Add(new TextCitation(blockLocation));
                }
                else if (citationsDelta.Citation.TryPickPageLocation(out CitationPageLocation? pageLocation))
                {
                    this.citations.Add(new TextCitation(pageLocation));
                }
            }

            return string.Empty;
        }

        public void FinishBlock()
        {
            if (this.textBlock is not null)
            {
                this.textBlock = new TextBlock
                {
                    Text = this.contentBuilder.ToString(),
                    Citations = this.citations
                };
            }
            else if (this.thinkingBlock is not null)
            {
                this.thinkingBlock = new ThinkingBlock
                {
                    Signature = this.signatureBuilder.ToString(),
                    Thinking = this.contentBuilder.ToString()
                };
            }
        }

        /// <summary>
        /// Creates a message parameter for tool use blocks to include in conversation history.
        /// </summary>
        /// <returns>A <see cref="MessageParam"/> containing the tool use information, or null if no tool use block exists.</returns>
        private MessageParam? GetToolUseMessage()
        {
            if (this.toolUseBlock is null)
            {
                return null;
            }

            return new MessageParam
            {
                Role = Role.Assistant,
                Content = new MessageParamContent(
                    [
                        new ContentBlockParam(
                            new ToolUseBlockParam
                            {
                                Name = this.toolUseBlock.Name,
                                ID = this.toolUseBlock.ID,
                                Input = this.toolUseBlock.Input
                            })
                    ])
            };
        }

        /// <summary>
        /// Creates a message parameter for thinking blocks with signatures to include in conversation history.
        /// The signature blob refers to full, encrypted thinking on Anthropic side.
        /// </summary>
        /// <returns>A <see cref="MessageParam"/> containing the thinking block with signature, or null if no signature exists.</returns>
        private MessageParam? GetThinkingSignatureMessage()
        {
            if (this.signatureBuilder.Length == 0)
            {
                return null;
            }

            return new MessageParam
            {
                Role = Role.Assistant,
                Content = new MessageParamContent(
                    [
                        new ContentBlockParam(
                            new ThinkingBlockParam
                            {
                                Signature = this.signatureBuilder.ToString(),
                                Thinking = this.contentBuilder.ToString()
                            })
                    ])
            };
        }

        /// <summary>
        /// Gets the complete accumulated content from all processed delta events.
        /// </summary>
        /// <returns>The complete content string built from all delta events.</returns>
        public string GetContent()
        {
            return this.contentBuilder.ToString();
        }

        /// <summary>
        /// Gets the complete accumulated signature from all processed delta events.
        /// </summary>
        /// <returns>The complete signature string built from all delta events.</returns>
        public string? GetSignature()
        {
            return this.signatureBuilder.Length == 0 ? null : this.signatureBuilder.ToString();
        }
    }
}
