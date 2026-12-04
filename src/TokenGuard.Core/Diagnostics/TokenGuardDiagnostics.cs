namespace TokenGuard.Core.Diagnostics;

/// <summary>
///     Provides the names that tracing and metrics collectors subscribe to in order to receive TokenGuard telemetry.
/// </summary>
/// <remarks>
///     <para>
///         TokenGuard writes activities and measurements through the diagnostics types built into .NET. Pass these names to an
///         OpenTelemetry-compatible collector, an <see cref="System.Diagnostics.ActivityListener" />, or a
///         <see cref="System.Diagnostics.Metrics.MeterListener" />.
///     </para>
///     <para>
///         The activity, event, and instrument names are stable. Compare them against
///         <see cref="System.Diagnostics.Activity.OperationName" />, <see cref="System.Diagnostics.ActivityEvent.Name" />, and
///         <see cref="System.Diagnostics.Metrics.Instrument.Name" /> to filter TokenGuard telemetry.
///     </para>
/// </remarks>
/// <example>
///     <code>
///     builder.Services.AddOpenTelemetry()
///         .WithTracing(tracing => tracing.AddSource(TokenGuardDiagnostics.ActivitySourceName))
///         .WithMetrics(metrics => metrics.AddMeter(TokenGuardDiagnostics.MeterName));
///     </code>
/// </example>
public static class TokenGuardDiagnostics
{
    /// <summary>
    ///     The name of the <see cref="System.Diagnostics.ActivitySource" /> that TokenGuard starts its activities on.
    /// </summary>
    public const string ActivitySourceName = "TokenGuard";

    /// <summary>
    ///     The name of the <see cref="System.Diagnostics.Metrics.Meter" /> that TokenGuard creates its instruments on.
    /// </summary>
    public const string MeterName = "TokenGuard";

    /// <summary>
    ///     The name of the activity that TokenGuard starts for each <c>PrepareAsync</c> call.
    /// </summary>
    public const string PrepareActivityName = "tokenguard.prepare";

    /// <summary>
    ///     The name of the activity that TokenGuard starts for each compaction strategy call, as a child of the prepare activity.
    /// </summary>
    public const string CompactActivityName = "tokenguard.compact";

    /// <summary>
    ///     The name of the activity that the LLM summarization strategy starts for each summarizer call, as a child of the compact
    ///     activity.
    /// </summary>
    public const string SummarizeActivityName = "tokenguard.summarize";

    /// <summary>
    ///     The name of the activity event that TokenGuard adds to the prepare activity when emergency truncation removes messages.
    /// </summary>
    public const string EmergencyTruncationEventName = "tokenguard.emergency_truncation";

    /// <summary>
    ///     The name of the counter that TokenGuard increments for each prepare call that returns a result.
    /// </summary>
    public const string PrepareCountInstrumentName = "tokenguard.prepare.count";

    /// <summary>
    ///     The name of the histogram that records the duration, in seconds, of each prepare call that returns a result.
    /// </summary>
    public const string PrepareDurationInstrumentName = "tokenguard.prepare.duration";

    /// <summary>
    ///     The name of the histogram that records the duration, in seconds, of each compaction strategy call.
    /// </summary>
    public const string CompactionDurationInstrumentName = "tokenguard.compaction.duration";

    /// <summary>
    ///     The name of the histogram that records the duration, in seconds, of each summarizer call.
    /// </summary>
    public const string SummarizationDurationInstrumentName = "tokenguard.summarization.duration";

    /// <summary>
    ///     The name of the histogram that records, once per prepare call, the seconds spent counting tokens during that call.
    /// </summary>
    public const string TokenCountingDurationInstrumentName = "tokenguard.token_counting.duration";

    /// <summary>
    ///     The name of the histogram that records the estimated tokens in the payload of each prepare call that returns a result.
    /// </summary>
    public const string ContextTokensInstrumentName = "tokenguard.context.tokens";

    /// <summary>
    ///     The name of the histogram that records the tokens removed by each prepare call that ran the compaction strategy.
    /// </summary>
    public const string CompactionTokensReclaimedInstrumentName = "tokenguard.compaction.tokens_reclaimed";

    /// <summary>
    ///     The name of the counter that TokenGuard increments by the messages masked, summarized, or dropped in each prepare call
    ///     that ran the compaction strategy.
    /// </summary>
    public const string CompactionMessagesInstrumentName = "tokenguard.compaction.messages";

    /// <summary>
    ///     The name of the counter that TokenGuard increments for each summarizer call that throws.
    /// </summary>
    public const string SummarizationFailuresInstrumentName = "tokenguard.summarization.failures";

    /// <summary>
    ///     The name of the counter that TokenGuard increments for each prepare call in which emergency truncation removes messages.
    /// </summary>
    public const string EmergencyTruncationCountInstrumentName = "tokenguard.emergency_truncation.count";

    /// <summary>
    ///     The name of the counter that TokenGuard increments for each tool result stored shortened because its estimate was above
    ///     the tool result limit.
    /// </summary>
    public const string ToolResultTruncatedInstrumentName = "tokenguard.tool_result.truncated";

    /// <summary>
    ///     The name of the histogram that records, for each model response that supplies provider input tokens, the provider value
    ///     minus the last estimate, divided by the provider value.
    /// </summary>
    public const string EstimateErrorRatioInstrumentName = "tokenguard.estimate.error_ratio";

    /// <summary>
    ///     The name of the counter that TokenGuard increments each time a conversation health signal starts.
    /// </summary>
    public const string HealthSignalsInstrumentName = "tokenguard.health.signals";
}
