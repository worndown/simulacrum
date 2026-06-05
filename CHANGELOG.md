# Changelog

## [Unreleased]

## [1.2.0] - 2026-06-05

- Added conversation APIs and services, including `Conversation`/`IConversationService`, persistence and querying abstractions, optimistic-concurrency helpers, usage tracking, automatic conversation naming, and dependency injection registration for conversation workflows.
- Added chat context processing and telemetry support, including reasoning-stripping context builders plus activity and metric instrumentation for turns, model calls, tool calls, and store operations.
- Added `AI.Tests` coverage for conversation flows, streaming and manual tool modes, rollback behavior, context processing, and conversation store helper methods.
- Updated Anthropic request conversion to stop sending `temperature` and `top_p`, and bumped Google GenAI, Model Context Protocol, and supporting `Microsoft.Extensions.*` dependencies.

## [1.1.2] - 2026-06-03

- Added chat client metadata for provider clients.

## [1.1.1] - 2026-06-01

- Updated reasoning handling for Anthropic models.
- Added support for Anthropic Opus 4.7 and Opus 4.8.

## [1.1.0] - 2026-05-31

- Added summarization service abstractions (`ISummarizer`, `ITokenizer`, and `SummaryResponse<T>`) and a core `Summarizer` implementation for generating conversation titles from user prompts.
- Updated OpenAI, Azure OpenAI, Anthropic, Google, and DeepSeek chat clients to expose `ISummarizer` through `IChatClient.GetService(...)`.
- Added an OpenAI tokenizer implementation backed by `Tiktoken` and wired the dependency into the OpenAI and Azure provider projects.
- Added unit tests covering summarizer request shaping, fallback behavior, and provider service registration for the new summarization service.

## [1.0.0] - 2026-05-30

- Initial release
