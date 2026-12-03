namespace Simulacrum.AI.Clients.OpenAI.Completions
{
    using System.Buffers;
    using System.Diagnostics;
    using global::OpenAI.Chat;

    /// <summary>
    /// Accumulates streamed OpenAI-compatible tool call fragments and reconstructs complete tool calls.
    /// </summary>
    /// <remarks>
    /// Streaming tool call updates may arrive in multiple chunks, with the tool call id, function name,
    /// and function arguments delivered separately over time. This builder groups updates by the provider's
    /// tool-call index and preserves the argument byte sequence until a final <see cref="ChatToolCall"/>
    /// can be created.
    /// </remarks>
    internal class StreamingToolCallsBuilder
    {
        private readonly Dictionary<int, ToolCallState> indexToToolCall = [];
        private readonly List<ToolCallState> toolCalls = [];

        /// <summary>
        /// Appends the next streamed tool call update to the accumulated state for its tool-call index.
        /// </summary>
        /// <param name="toolCallUpdate">The partial tool call update emitted by the streaming API.</param>
        public void Append(StreamingChatToolCallUpdate toolCallUpdate)
        {
            if (!this.indexToToolCall.TryGetValue(toolCallUpdate.Index, out ToolCallState? state))
            {
                state = new ToolCallState(toolCallUpdate.Index);
                this.indexToToolCall.Add(toolCallUpdate.Index, state);
                this.toolCalls.Add(state);
            }

            if (toolCallUpdate.ToolCallId != null)
            {
                state.CallId = toolCallUpdate.ToolCallId;
            }

            if (toolCallUpdate.FunctionName != null)
            {
                state.FunctionName = toolCallUpdate.FunctionName;
            }

            if (toolCallUpdate.FunctionArgumentsUpdate != null && !toolCallUpdate.FunctionArgumentsUpdate.ToMemory().IsEmpty)
            {
                state.FunctionArguments.Append(toolCallUpdate.FunctionArgumentsUpdate);
            }
        }

        /// <summary>
        /// Takes snapshots of the accumulated fragments, including incomplete metadata and empty arguments.
        /// </summary>
        /// <returns>One snapshot per observed tool-call index, in first-observed order.</returns>
        public IReadOnlyList<ToolCallSnapshot> Build()
        {
            List<ToolCallSnapshot> snapshots = [];

            foreach (ToolCallState state in this.toolCalls)
            {
                snapshots.Add(new ToolCallSnapshot(state.Index, state.CallId, state.FunctionName,
                    BinaryData.FromBytes(state.FunctionArguments.Build().ToArray())));
            }

            return snapshots;
        }

        internal sealed record ToolCallSnapshot(int Index, string? CallId, string? FunctionName, BinaryData FunctionArguments);

        private sealed class ToolCallState(int index)
        {
            internal int Index { get; } = index;
            internal string? CallId { get; set; }
            internal string? FunctionName { get; set; }
            internal SequenceBuilder<byte> FunctionArguments { get; } = new();
        }

        /// <summary>
        /// Builds a <see cref="ReadOnlySequence{T}"/> from appended memory segments without copying on each append.
        /// </summary>
        /// <typeparam name="T">The element type stored in the sequence.</typeparam>
        private class SequenceBuilder<T>
        {
            private Segment? first;
            private Segment? last;

            /// <summary>
            /// Appends a new segment to the sequence under construction.
            /// </summary>
            /// <param name="data">The segment to append.</param>
            public void Append(ReadOnlyMemory<T> data)
            {
                if (this.first is null)
                {
                    Debug.Assert(this.last is null);
                    this.first = new Segment(data);
                    this.last = this.first;
                }
                else
                {
                    this.last = this.last!.Append(data);
                }
            }

            /// <summary>
            /// Produces the final sequence from the appended segments.
            /// </summary>
            /// <returns>A sequence containing all appended segments in order.</returns>
            public ReadOnlySequence<T> Build()
            {
                if (this.first is null)
                {
                    Debug.Assert(this.last is null);
                    return ReadOnlySequence<T>.Empty;
                }

                if (this.first == this.last)
                {
                    Debug.Assert(this.first.Next is null);
                    return new ReadOnlySequence<T>(this.first.Memory);
                }

                return new ReadOnlySequence<T>(this.first, 0, this.last!, this.last!.Memory.Length);
            }

            private sealed class Segment : ReadOnlySequenceSegment<T>
            {
                public Segment(ReadOnlyMemory<T> items) : this(items, 0)
                {
                }

                private Segment(ReadOnlyMemory<T> items, long runningIndex)
                {
                    Debug.Assert(runningIndex >= 0);
                    this.Memory = items;
                    this.RunningIndex = runningIndex;
                }

                public Segment Append(ReadOnlyMemory<T> items)
                {
                    long runningIndex;
                    checked
                    {
                        runningIndex = this.RunningIndex + this.Memory.Length;
                    }

                    Segment segment = new Segment(items, runningIndex);
                    this.Next = segment;
                    return segment;
                }
            }
        }
    }
}
