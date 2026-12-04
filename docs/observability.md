# Observability

TokenGuard reports what it does in three ways: log records, tracing activities, and metrics. All three are off until you
connect something to them, and none of them changes how a conversation is prepared.

- **Logs** go to the `ILoggerFactory` you supply. They tell you what happened in one conversation.
- **Activities** are started on an `ActivitySource` named `TokenGuard`. They tell you where the time goes.
- **Metrics** are recorded on a `Meter` named `TokenGuard`. They tell you how TokenGuard behaves across all conversations.

TokenGuard writes only to these standard .NET types. It has no sink, exporter, or console output of its own.

## Enabling logging

### With dependency injection

Register logging and call `AddConversationContext`. Contexts created by the resolved `IConversationContextFactory` log
through the container's `ILoggerFactory` without further setup. The container registers `IConversationContextFactory`
only; inject the interface. `ConversationContextFactory` is for construction without dependency injection, shown below.

```csharp
services.AddLogging();
services.AddConversationContext(builder => builder.WithMaxTokens(100_000));
```

`AddLogging()` registers no provider, so nothing is printed until you add one. To see the records in a console, add the
`Microsoft.Extensions.Logging.Console` package and call
`services.AddLogging(logging => logging.AddConsole().SetMinimumLevel(LogLevel.Debug))`. The
[Observability section of the README](../README.md#observability) has a complete program that prints log records,
activities, and metrics.

### Without dependency injection

Pass a logger factory to the builder.

```csharp
var configuration = new ConversationConfigBuilder()
    .WithMaxTokens(100_000)
    .WithLoggerFactory(loggerFactory)
    .Build();

var factory = new ConversationContextFactory(configuration);
```

A custom strategy registered with `WithCompactionStrategy` receives the same resolved logger factory through
`CompactionStrategyContext.LoggerFactory`. Create its logger in the factory callback and pass it to the strategy:

```csharp
builder.WithCompactionStrategy(context => new MyCompactionStrategy(
    context.TokenCounter, context.LoggerFactory.CreateLogger<MyCompactionStrategy>()));
```

The callback runs once per conversation. `ContextName` is the named profile or `default`. Configure your strategy's logger
category when it falls outside the `TokenGuard` namespace. Context scopes apply while the strategy runs.

A logger factory set with `WithLoggerFactory` takes precedence over the container's. With no logger factory at all,
TokenGuard writes no log records.

### Categories

Each library type logs under its full name. Core logs summarizer calls under the summarizer implementation's full type name,
including a custom `ILlmSummarizer`; configure that category too if it is outside the `TokenGuard` namespace.
The `Provider` field is the summarizer's type name, such as `OpenAISummarizer`, rather than a provider label.
The `Model` field of event 5000 is null because the public summarizer contract does not expose a model identifier.

| Category | Writes |
| --- | --- |
| `TokenGuard.Core.ConversationContext` | Recorded messages, prepare calls, emergency truncation, every health signal except `CheckpointChurn`, the conversation summary |
| `TokenGuard.Core.Strategies.TieredCompactionStrategy` | Which compaction stage produced the result |
| `TokenGuard.Core.Strategies.SlidingWindowStrategy` | Masking of old tool results |
| `TokenGuard.Core.Strategies.LlmSummarizationStrategy` | Summarization paths, skips, checkpoint changes, and the `CheckpointChurn` health signal |
| `TokenGuard.Extensions.OpenAI.OpenAISummarizer` | OpenAI summarizer calls |
| `TokenGuard.Extensions.Anthropic.AnthropicSummarizer` | Anthropic summarizer calls |

### Conversation ID, context name, and turn

Every context gets a conversation ID when it is created; read it from `IConversationContext.ConversationId` to
correlate TokenGuard's records with your own. Records in the `TokenGuard.Core.ConversationContext` category carry
`ConversationId` and `ContextName` as structured properties, and records written during `PrepareAsync()` also carry `Turn`. `ContextName` is the
name the configuration was registered under, or `default` for the default configuration. `Turn` counts the prepare calls
that saw new history: it goes up by one on each `PrepareAsync()` call made after a message was recorded. The
`tokenguard.turn` tag and the `Turns` figure of the `ConversationSummary` record count the same thing. It is a different
thing from the turn groups that emergency truncation drops, which come from message roles.

Records from the strategies and summarizers get the same three properties from a logging scope that the context opens
around the compaction strategy. To see them on those records, turn on scopes in your logging provider (for example
`IncludeScopes` for the console provider).

## What each level contains

| Level | Contents |
| --- | --- |
| `Trace` | One record per recorded message and one per masked tool result. A long conversation produces thousands of lines. |
| `Debug` | Every compaction decision: below-trigger prepare calls, the sliding-window pass, the summarization path and why it skipped, checkpoint changes, the tiered result, the emergency truncation evaluation, summarizer calls, estimate corrections, and the provider correction included in each prepare call's totals. Nothing at this level is written per message. |
| `Information` | One record for each prepare call that ran the compaction strategy, one when a health signal clears, and one summary when a context that was prepared at least once is disposed. |
| `Warning` | Emergency truncation removed messages, a summarization failure was absorbed, or a health signal started. |
| `Error` | The prepared payload is over budget, pinned messages alone exceed the maximum, summarization keeps failing, or prepare calls keep ending over budget. |

A `Debug` log of one conversation is enough to reconstruct every compaction decision.

## Event IDs

Ranges: 1000 to 1999 context lifecycle, 2000 to 2999 sliding window, 3000 to 3999 summarization, 4000 to 4999 tiered
strategy, 5000 to 5999 provider summarizers, 6000 to 6999 health signals.

| Event ID | Name | Level | Meaning |
| --- | --- | --- | --- |
| 1000 | MessageRecorded | Trace | A message was recorded. Carries role, pinned flag, and segment count. |
| 1001 | EstimateAnchored | Debug | The provider reported its input tokens. Carries the provider total, the last estimate (the total reported for the last prepared payload, with the correction then active), and the signed correction applied to later estimates (the provider total minus the summed message estimates of that payload). |
| 1010 | PrepareBelowTrigger | Debug | A prepare call returned the history unchanged because the total is below the compaction trigger. Carries total, trigger, and maximum tokens. |
| 1011 | CompactionCompleted | Information | A prepare call ran the compaction strategy. Carries outcome, tokens before and after, messages compacted, messages dropped by emergency truncation, strategy name, and elapsed milliseconds. |
| 1012 | EmergencyTruncationApplied | Warning | Emergency truncation removed messages. Carries the count and the token totals before and after. |
| 1013 | SummarizationFailed | Warning | The strategy reported a summarization failure and returned a result without a summary. The exception is attached; for an empty answer from a provider summarizer its message states the finish reason and the output tokens, and for a refusal from the OpenAI summarizer it also carries the refusal text. |
| 1014 | PrepareOverBudget | Error | The prepared payload exceeds the effective maximum (maximum tokens plus overrun tolerance). Carries the outcome, final tokens, and the effective maximum. |
| 1015 | PinnedBudgetExceeded | Error | Pinned messages alone exceed the maximum. Written before `PinnedTokenBudgetExceededException` is thrown. |
| 1016 | EmergencyTruncationEvaluated | Debug | The prepared payload exceeded the emergency trigger. Carries current tokens, the trigger, drop units considered and dropped (`TurnGroups` and `TurnGroupsDropped`: each whole turn group before the newest one, and each user message or model message with its tool results inside the newest one), the index of the first unpinned message that is always kept (`PreservedFloorIndex`: the user message that opened the tool loop when the payload ends with a tool result, otherwise the start of the preserved floor), and whether the kept messages alone still exceed the trigger. |
| 1017 | PinnedMessagePlaced | Debug | One pinned message was placed in a prepared payload that was reassembled around pinned messages. Carries the message's index in the recorded history and its index in the prepared payload. |
| 1018 | ProviderCorrectionApplied | Debug | A prepare call included a provider correction in its token totals. Carries the correction, the summed message estimates of the payload the provider measured (`CorrectionBaseTokens`), and the part of the correction included in the total before compaction and in the total of the prepared payload. Written on every prepare call while the correction is not zero. |
| 1019 | StrategyFailed | Error | The compaction strategy threw and `PrepareAsync()` rethrew the exception to the caller. The exception is attached. A cancelled call (`OperationCanceledException`) writes no record. |
| 1020 | ToolResultShortened | Debug | A recorded tool result was above the tool result limit and was stored shortened. Carries the tool call ID, tool name, the estimated tokens of the result as given and as stored, and the limit. Written once per shortened result. |
| 2000 | SlidingWindowApplied | Debug | One sliding-window pass. Carries message count, available tokens, tokens before and after, window size, protected messages, and tool results masked. |
| 2001 | ToolResultMasked | Trace | One tool result was replaced with a placeholder. Carries message index, tool call ID, tool name, and the message's tokens before and after. |
| 3000 | SummarizationPathSelected | Debug | Summarization started with or without a reusable checkpoint. Carries the protected tail's first index and size, the number and token total of older messages, and the target summary size. |
| 3010 | SummarizationSkippedNothingToSummarize | Debug | History returned unchanged: every message is inside the protected tail. |
| 3011 | PromotedSummaryOvershot | Debug | History returned unchanged: a summary extended to more messages still exceeded the available tokens. |
| 3012 | RefreshedSummaryOvershot | Debug | History returned unchanged: a smaller rewrite of the saved summary still exceeded the available tokens. |
| 3013 | SummarizationSkippedInsufficientBudget | Debug | History returned unchanged: the tokens left after the protected tail are below the minimum summary size. |
| 3014 | FirstSummaryOvershot | Debug | History returned unchanged: the first summary still exceeded the available tokens. |
| 3015 | SummarizationSkippedRejectedAttempt | Debug | History returned unchanged without a summarizer call: an earlier attempt over the same messages with the same available tokens threw or exceeded them. Carries the message count and the available tokens. |
| 3020 | SummaryCheckpointCreated | Debug | A summary checkpoint was saved or replaced. |
| 3021 | SummaryCheckpointReused | Debug | A saved checkpoint was reused without calling the summarizer. |
| 3022 | SummaryCheckpointCleared | Debug | A saved checkpoint was discarded. `Reason` is `HistoryShorterThanCheckpoint` or `SummarizedPrefixChanged`. |
| 4000 | TieredResultSelected | Debug | Which stage's result the tiered strategy returned and why. `Reason` is `SlidingWindowSufficient`, `NoSummarizerConfigured`, `SummarizationSucceeded`, `SummarizationOvershot`, or `SummarizationThrew`. |
| 5000 | SummarizerCallStarting | Debug | A provider summarizer request is about to be sent. Carries the summarizer type name as provider, message count, target tokens, and a null model field. |
| 5001 | SummarizerCallCompleted | Debug | A provider summarizer request returned. Carries elapsed milliseconds, summary length in characters, provider-reported input, output, and reasoning tokens, and the normalized finish reason. |
| 5002 | SummarizerCallFailed | Debug | A provider summarizer request failed. Carries elapsed milliseconds and the exception type. When the provider answered and the answer was rejected as empty or refused, also carries the provider-reported output and reasoning tokens and the finish reason; these are null when the request itself failed. The exception itself is logged once, by event 1013. |
| 5003 | SummarizerOutputCut | Warning | A provider summarizer answer was cut at the output limit of the request (OpenAI finish reason `length`, Anthropic stop reason `max_tokens`). The summary is used as it arrived, so its last section can be incomplete. Carries provider, the output limit in tokens, and the provider-reported output tokens, which are null when not reported. |
| 6001 | EstimatorDriftDetected | Warning | Health signal started: the token estimate differs from the provider-reported value by more than the threshold. |
| 6002 | RepeatedCompactionDetected | Warning | Health signal started: the strategy ran on consecutive turns. Carries the tokens reclaimed on each. |
| 6003 | LowCompactionYieldDetected | Warning | Health signal started: a strategy run reclaimed almost nothing. |
| 6004 | SummarizationFailureStreakDetected | Error | Health signal started: summarization failed on consecutive strategy runs. |
| 6005 | RepeatedOverBudgetDetected | Error | Health signal started: consecutive prepare calls ended over budget. |
| 6006 | PinnedPressureDetected | Warning | Health signal started: pinned messages use a large share of the maximum. |
| 6007 | CheckpointChurnDetected | Warning | Health signal started: the summary checkpoint was cleared and rebuilt on consecutive summarization runs. |
| 6050 | HealthSignalCleared | Information | The condition behind a health signal stopped holding. `Signal` names it. |
| 6100 | ConversationSummary | Information | A context was disposed. Carries turns, prepare calls, strategy runs, tokens reclaimed, summarizer calls and failures, emergency truncations, peak prepared tokens, and the largest estimator drift. |

## Activities

Subscribe to the source by name. No activity object is created while nothing listens.

```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing.AddSource(TokenGuardDiagnostics.ActivitySourceName))
    .WithMetrics(metrics => metrics.AddMeter(TokenGuardDiagnostics.MeterName));
```

TokenGuard does not reference OpenTelemetry. The snippet needs the `OpenTelemetry.Extensions.Hosting` package in your
application, and an exporter to send the data somewhere: `OpenTelemetry.Exporter.Console` with `AddConsoleExporter()`
on both builders prints it. An `ActivityListener` and a `MeterListener` work as well.

| Activity | Constant | Covers | Tags |
| --- | --- | --- | --- |
| `tokenguard.prepare` | `TokenGuardDiagnostics.PrepareActivityName` | One `PrepareAsync()` call | `tokenguard.conversation.id`, `tokenguard.context.name`, `tokenguard.turn`, `tokenguard.tokens.max`, `tokenguard.tokens.before`, `tokenguard.tokens.after`, `tokenguard.outcome`, `tokenguard.messages.compacted` |
| `tokenguard.compact` | `TokenGuardDiagnostics.CompactActivityName` | One compaction strategy call. Child of `tokenguard.prepare`. | `tokenguard.strategy`, `tokenguard.tokens.available`, `tokenguard.tokens.before`, `tokenguard.tokens.after`, `tokenguard.messages.affected` |
| `tokenguard.summarize` | `TokenGuardDiagnostics.SummarizeActivityName` | One summarizer call made by the LLM summarization strategy. Child of `tokenguard.compact`. | `tokenguard.messages.count`, `tokenguard.tokens.target`, `tokenguard.finish_reason`, `tokenguard.tokens.output`, `tokenguard.tokens.reasoning` |

Additional tags on every successfully returned `tokenguard.prepare` activity:

| Tag | Result member and meaning |
| --- | --- |
| `tokenguard.tool_results.masked` | `ToolResultsMasked`: segments replaced in the selected masking output before emergency truncation |
| `tokenguard.messages.summarized` | `MessagesSummarized`: input messages replaced by the selected summary, including checkpoint reuse |
| `tokenguard.messages.dropped` | `MessagesDropped`: messages removed by emergency truncation |
| `tokenguard.summarization.status` | `SummarizationStatus`: `NotNeeded`, `CheckpointReused`, `NewSummary`, `Failed`, `SkippedPreviousFailure` |
| `tokenguard.prefix.messages` | `UnchangedPrefixMessages`: leading messages identical to the previous successful view; first prepare zero |
| `tokenguard.prefix.tokens` | `UnchangedPrefixTokens`: prefix tokens under the current provider correction; first prepare zero |
| `tokenguard.tokens.pinned` | `TokenBreakdown.Pinned` |
| `tokenguard.tokens.summary` | `TokenBreakdown.Summary` |
| `tokenguard.tokens.masked` | `TokenBreakdown.Masked` |
| `tokenguard.tokens.tool_results` | `TokenBreakdown.ToolResults` |
| `tokenguard.tokens.other` | `TokenBreakdown.Other` |

Stage counts describe selected strategy output before emergency truncation. Discarded trial masking is excluded;
masked messages later dropped still contribute to the masking count. The breakdown describes the final view, classifying
whole messages in this order: pinned, summarized, masked, containing tool results, other. Mixed masked messages include
retained segments in the masked category. Categories include framing and proportional provider correction; cumulative
category boundaries allocate rounding so their sum equals the final total. When every message estimate is zero,
any provider correction belongs to the first message's category, or `Other` for an empty view. These are estimated shares, not
provider-reported per-kind usage. A custom strategy that leaves stage properties at their defaults reports zero counts
and `NotNeeded`; the context still calculates its final-view breakdown and prefix.

`Failed` includes an exception or a summary rejected for exceeding the budget. `SkippedPreviousFailure` means an identical
history and budget failed before. `NotNeeded` includes no configured summarizer, no old messages, and insufficient room
for a useful first summary. Prefix comparison uses role and segment values, including tool identity, and ignores
observational metadata. It compares with the previous successfully returned view and retains one private snapshot for
reporting only. Stability of that payload prefix does not guarantee provider cache hits.

`tokenguard.tokens.before` and `tokenguard.tokens.after` on `tokenguard.prepare` are the `TokensBeforeCompaction` and
`TokensAfterCompaction` of the returned `PrepareResult`. Both include the provider correction when one is known, as do
the token figures of events 1010, 1011, 1012, 1014, and 1016, the `tokenguard.context.tokens` and
`tokenguard.compaction.tokens_reclaimed` measurements, and the health signals. The same tags on `tokenguard.compact`,
and the figures logged by the strategies, are sums of per-message estimates without the correction.

`tokenguard.finish_reason`, `tokenguard.tokens.output`, and `tokenguard.tokens.reasoning` are set by Core when an
`ILlmSummarizer` returns a response, including one rejected as empty or refused. Finish reasons are normalized to
`completed`, `output_limit`, `refused`, or `other` from `SummarizerFinishReason`. Unknown enum values map to `other`.
A token count the summarizer does not report adds no tag. An empty answer with `output_limit` and reasoning tokens
close to the output tokens means reasoning used the whole summary budget.

Status and events:

- `tokenguard.prepare` ends with status `Ok`, or `Error` when the outcome is `CompactionInsufficient` or `CannotCompact`,
  or when `PinnedTokenBudgetExceededException` is thrown.
- A compaction strategy that throws sets status `Error` on `tokenguard.compact` and `tokenguard.prepare`, with the
  exception type name as the status description. A cancelled call (`OperationCanceledException`) leaves both unset.
- Emergency truncation adds a `tokenguard.emergency_truncation` event
  (`TokenGuardDiagnostics.EmergencyTruncationEventName`) to `tokenguard.prepare` with the tag
  `tokenguard.messages.dropped`.
- A summarizer call that throws sets status `Error` on `tokenguard.summarize` and adds an `exception` event. When the
  strategy absorbs the failure, `tokenguard.prepare` still ends with `Ok`, because the call succeeded.

## Metrics

Every instrument is tagged with `tokenguard.context.name`. No instrument carries the conversation ID or any other
per-conversation value. Durations are measured only while the instrument has a listener.

| Instrument | Constant | Type | Unit | Additional tags | Records |
| --- | --- | --- | --- | --- | --- |
| `tokenguard.prepare.count` | `TokenGuardDiagnostics.PrepareCountInstrumentName` | Counter | `{call}` | `tokenguard.outcome` | Every prepare call that returns a result |
| `tokenguard.prepare.duration` | `TokenGuardDiagnostics.PrepareDurationInstrumentName` | Histogram | `s` | `tokenguard.outcome` | Every prepare call that returns a result |
| `tokenguard.compaction.duration` | `TokenGuardDiagnostics.CompactionDurationInstrumentName` | Histogram | `s` | `tokenguard.strategy` | Every compaction strategy call |
| `tokenguard.summarization.duration` | `TokenGuardDiagnostics.SummarizationDurationInstrumentName` | Histogram | `s` | `tokenguard.result` (`success`, `failure`) | Every summarizer call |
| `tokenguard.token_counting.duration` | `TokenGuardDiagnostics.TokenCountingDurationInstrumentName` | Histogram | `s` | none | Once per prepare call: the time spent counting tokens during that call |
| `tokenguard.context.tokens` | `TokenGuardDiagnostics.ContextTokensInstrumentName` | Histogram | `{token}` | `tokenguard.outcome` | Every prepare call that returns a result: the estimated size of the prepared payload |
| `tokenguard.compaction.tokens_reclaimed` | `TokenGuardDiagnostics.CompactionTokensReclaimedInstrumentName` | Histogram | `{token}` | none | Every prepare call that ran the strategy: tokens before minus tokens after |
| `tokenguard.compaction.messages` | `TokenGuardDiagnostics.CompactionMessagesInstrumentName` | Counter | `{message}` | `tokenguard.kind` (`masked`, `summarized`, `dropped`) | Every prepare call that ran the strategy: messages changed, by kind |
| `tokenguard.summarization.failures` | `TokenGuardDiagnostics.SummarizationFailuresInstrumentName` | Counter | `{failure}` | none | Every summarizer call that threw |
| `tokenguard.emergency_truncation.count` | `TokenGuardDiagnostics.EmergencyTruncationCountInstrumentName` | Counter | `{truncation}` | none | Every prepare call in which emergency truncation removed messages |
| `tokenguard.estimate.error_ratio` | `TokenGuardDiagnostics.EstimateErrorRatioInstrumentName` | Histogram | `1` | none | Every `RecordModelResponse` call that supplies `providerInputTokens`: the provider value minus the total reported for the last prepared payload, divided by the provider value |
| `tokenguard.health.signals` | `TokenGuardDiagnostics.HealthSignalsInstrumentName` | Counter | `{signal}` | `tokenguard.signal` | Each time a health signal starts |
| `tokenguard.tool_result.truncated` | `TokenGuardDiagnostics.ToolResultTruncatedInstrumentName` | Counter | `{result}` | `tokenguard.tool.name` | Every tool result stored shortened because its estimate was above the tool result limit |

A prepare call that throws records no prepare measurement. A summarizer call that is cancelled by the caller records
neither a duration nor a failure.

## Health signals

A health signal is a pattern across turns that a single record cannot show. Each context watches for these on its own
conversation. TokenGuard only reports them; it never changes thresholds, switches strategies, or retries.

Each signal writes one record and increments `tokenguard.health.signals` when its condition starts to hold. It writes
nothing more while the condition keeps holding, and one `HealthSignalCleared` record when it stops.

| Signal | Event ID | Level | Starts when |
| --- | --- | --- | --- |
| `EstimatorDrift` | 6001 | Warning | The estimate differs from the provider-reported input tokens by more than 10% of the provider value |
| `RepeatedCompaction` | 6002 | Warning | The strategy ran on 3 consecutive turns |
| `LowCompactionYield` | 6003 | Warning | The strategy ran and reclaimed less than 5% of the tokens it started with |
| `SummarizationFailureStreak` | 6004 | Error | A summarization failure was reported on 3 consecutive strategy runs |
| `RepeatedOverBudget` | 6005 | Error | 2 consecutive prepare calls ended `CompactionInsufficient` or `CannotCompact` |
| `PinnedPressure` | 6006 | Warning | Pinned messages use more than 50% of the maximum tokens |
| `CheckpointChurn` | 6007 | Warning | The summary checkpoint was cleared and rebuilt on 3 consecutive summarization runs. Logged under the `TokenGuard.Core.Strategies.LlmSummarizationStrategy` category |

`LowCompactionYield` and `RepeatedCompaction` often start together but have different causes: a protected tail that is too
large, and a budget that is too small for the workload. The thresholds are fixed in this release.

A single summarization failure is a `Warning` (event 1013). A streak of them is an `Error` (event 6004).

A summarizer call that threw, or returned a summary too large for the budget, is not repeated while the history and the
available tokens stay the same. The skipped run writes event 3015, makes no summarizer call, and records no failure: it
adds nothing to `tokenguard.summarization.failures` or to the summarizer call count, writes no event 1013, and counts
toward `SummarizationFailureStreak` as a run without a failure, so it ends a streak.

When a context that had `PrepareAsync()` called at least once is disposed, it writes one `ConversationSummary` record with
the totals for the conversation.

## Privacy

TokenGuard never writes message text, system prompts, tool arguments, tool results, or summaries to logs, activities, or
metrics. Records carry counts, token totals, identifiers, and names.

- Tool names and tool call IDs are treated as metadata. They are written at `Debug` and `Trace`, and the tool name is the
  `tokenguard.tool.name` tag of `tokenguard.tool_result.truncated`.
- Exceptions from provider SDKs are attached to log records and activity events as received. Their messages are outside
  TokenGuard's control and may contain provider-supplied text.

## Stable names

These are a contract. Renaming one is a breaking change:

- event IDs and event names
- activity names
- instrument names
- tag names

Activity names, the emergency truncation event name, and instrument names are public constants on
`TokenGuardDiagnostics`, shown next to each name in the tables above. Use them to subscribe and filter so the compiler
checks the name.

Message wording is not part of the contract. Build alerts and dashboards on event IDs and names, not on message text.
