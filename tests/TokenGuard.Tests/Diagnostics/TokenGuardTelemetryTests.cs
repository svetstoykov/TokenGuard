using System.Diagnostics;
using System.Diagnostics.Metrics;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TokenGuard.Core;
using TokenGuard.Core.Abstractions;
using TokenGuard.Core.Diagnostics;
using TokenGuard.Core.Enums;
using TokenGuard.Core.Exceptions;
using TokenGuard.Core.Models;
using TokenGuard.Core.Models.Content;
using TokenGuard.Core.Options;
using TokenGuard.Core.Strategies;

namespace TokenGuard.Tests.Diagnostics;

[Collection(TelemetryCollection.Name)]
public sealed class TokenGuardTelemetryTests
{
    private const string Prepare = TokenGuardDiagnostics.PrepareActivityName;
    private const string Compact = TokenGuardDiagnostics.CompactActivityName;
    private const string Summarize = TokenGuardDiagnostics.SummarizeActivityName;

    [Fact]
    public void Names_AreTokenGuard()
    {
        // Arrange
        using var capture = new TelemetryCapture();

        // Act
        var source = TokenGuardTelemetry.ActivitySource;
        var meter = TokenGuardTelemetry.Meter;

        // Assert
        source.Name.Should().Be(TokenGuardDiagnostics.ActivitySourceName).And.Be("TokenGuard");
        meter.Name.Should().Be(TokenGuardDiagnostics.MeterName).And.Be("TokenGuard");
        source.Version.Should().NotBeNullOrEmpty().And.Be(meter.Version);
    }

    [Theory]
    [InlineData(TokenGuardDiagnostics.PrepareActivityName, "tokenguard.prepare")]
    [InlineData(TokenGuardDiagnostics.CompactActivityName, "tokenguard.compact")]
    [InlineData(TokenGuardDiagnostics.SummarizeActivityName, "tokenguard.summarize")]
    [InlineData(TokenGuardDiagnostics.EmergencyTruncationEventName, "tokenguard.emergency_truncation")]
    [InlineData(TokenGuardDiagnostics.PrepareCountInstrumentName, "tokenguard.prepare.count")]
    [InlineData(TokenGuardDiagnostics.PrepareDurationInstrumentName, "tokenguard.prepare.duration")]
    [InlineData(TokenGuardDiagnostics.CompactionDurationInstrumentName, "tokenguard.compaction.duration")]
    [InlineData(TokenGuardDiagnostics.SummarizationDurationInstrumentName, "tokenguard.summarization.duration")]
    [InlineData(TokenGuardDiagnostics.TokenCountingDurationInstrumentName, "tokenguard.token_counting.duration")]
    [InlineData(TokenGuardDiagnostics.ContextTokensInstrumentName, "tokenguard.context.tokens")]
    [InlineData(TokenGuardDiagnostics.CompactionTokensReclaimedInstrumentName, "tokenguard.compaction.tokens_reclaimed")]
    [InlineData(TokenGuardDiagnostics.CompactionMessagesInstrumentName, "tokenguard.compaction.messages")]
    [InlineData(TokenGuardDiagnostics.SummarizationFailuresInstrumentName, "tokenguard.summarization.failures")]
    [InlineData(TokenGuardDiagnostics.EmergencyTruncationCountInstrumentName, "tokenguard.emergency_truncation.count")]
    [InlineData(TokenGuardDiagnostics.ToolResultTruncatedInstrumentName, "tokenguard.tool_result.truncated")]
    [InlineData(TokenGuardDiagnostics.EstimateErrorRatioInstrumentName, "tokenguard.estimate.error_ratio")]
    [InlineData(TokenGuardDiagnostics.HealthSignalsInstrumentName, "tokenguard.health.signals")]
    public void PublicName_KeepsItsStableValue(string constant, string expected)
    {
        // Assert
        constant.Should().Be(expected);
    }

    [Fact]
    public void Meter_PublishesExactlyTheInstrumentsNamedByTheDiagnosticsConstants()
    {
        // Arrange
        var published = new List<string>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, _) =>
            {
                if (ReferenceEquals(instrument.Meter, TokenGuardTelemetry.Meter))
                    published.Add(instrument.Name);
            },
        };

        // Act
        listener.Start();

        // Assert
        published.Should().BeEquivalentTo(
            TokenGuardDiagnostics.PrepareCountInstrumentName, TokenGuardDiagnostics.PrepareDurationInstrumentName,
            TokenGuardDiagnostics.CompactionDurationInstrumentName, TokenGuardDiagnostics.SummarizationDurationInstrumentName,
            TokenGuardDiagnostics.TokenCountingDurationInstrumentName, TokenGuardDiagnostics.ContextTokensInstrumentName,
            TokenGuardDiagnostics.CompactionTokensReclaimedInstrumentName, TokenGuardDiagnostics.CompactionMessagesInstrumentName,
            TokenGuardDiagnostics.SummarizationFailuresInstrumentName, TokenGuardDiagnostics.EmergencyTruncationCountInstrumentName,
            TokenGuardDiagnostics.ToolResultTruncatedInstrumentName, TokenGuardDiagnostics.EstimateErrorRatioInstrumentName,
            TokenGuardDiagnostics.HealthSignalsInstrumentName);
    }

    [Fact]
    public async Task ScriptedConversation_EmitsOnePrepareActivityPerCallWithItsTags()
    {
        // Arrange
        using var capture = new TelemetryCapture();
        var contextName = NewContextName();

        // Act
        var outcomes = await RunScriptedConversationAsync(contextName);

        // Assert
        outcomes.Should().Equal(PrepareOutcome.Ready, PrepareOutcome.Compacted, PrepareOutcome.Compacted, PrepareOutcome.CompactionInsufficient);
        var prepares = capture.ActivitiesNamed(Prepare);
        prepares.Should().HaveCount(4);
        prepares.Select(activity => activity.GetTagItem("tokenguard.outcome")).Should().Equal(outcomes.Select(outcome => (object)outcome.ToString()));
        prepares.Select(activity => activity.GetTagItem("tokenguard.turn")).Should().Equal(1, 2, 3, 4);
        prepares.Select(activity => activity.GetTagItem("tokenguard.tokens.before")).Should().Equal(20, 85, 115, 245);
        prepares.Select(activity => activity.GetTagItem("tokenguard.tokens.after")).Should().Equal(20, 83, 35, 125);
        prepares.Select(activity => activity.GetTagItem("tokenguard.messages.compacted")).Should().Equal(0, 1, 5, 7);
        prepares.Should().OnlyContain(activity => contextName.Equals(activity.GetTagItem("tokenguard.context.name")));
        prepares.Should().OnlyContain(activity => 100.Equals(activity.GetTagItem("tokenguard.tokens.max")));
        prepares.Select(activity => activity.GetTagItem("tokenguard.conversation.id")).Distinct().Should().ContainSingle()
            .Which.Should().BeOfType<string>().Which.Should().NotBeEmpty();
    }

    [Fact]
    public async Task PrepareAsync_ReportsStructuredResultFiguresAsActivityTags()
    {
        // Arrange
        using var capture = new TelemetryCapture();
        using var context = CreateContext(NewContextName(), summarizer: null);
        context.AddUserMessage(Text('a', 20));
        await context.PrepareAsync();
        context.RecordModelResponse([new ToolUseContent("call", "search", Text('q', 10))], providerInputTokens: 25);
        context.RecordToolResult("call", "search", Text('r', 40));
        context.RecordModelResponse([new TextContent(Text('b', 10))]);

        // Act
        var result = await context.PrepareAsync();

        // Assert
        var activity = capture.ActivitiesNamed(Prepare).Last();
        activity.GetTagItem("tokenguard.tool_results.masked").Should().Be(result.ToolResultsMasked).And.Be(1);
        activity.GetTagItem("tokenguard.messages.summarized").Should().Be(result.MessagesSummarized);
        activity.GetTagItem("tokenguard.messages.dropped").Should().Be(result.MessagesDropped);
        activity.GetTagItem("tokenguard.summarization.status").Should().Be(result.SummarizationStatus.ToString());
        activity.GetTagItem("tokenguard.prefix.messages").Should().Be(result.UnchangedPrefixMessages).And.Be(1);
        activity.GetTagItem("tokenguard.prefix.tokens").Should().Be(result.UnchangedPrefixTokens).And.Be(25);
        activity.GetTagItem("tokenguard.tokens.pinned").Should().Be(result.TokenBreakdown.Pinned);
        activity.GetTagItem("tokenguard.tokens.summary").Should().Be(result.TokenBreakdown.Summary);
        activity.GetTagItem("tokenguard.tokens.masked").Should().Be(result.TokenBreakdown.Masked);
        activity.GetTagItem("tokenguard.tokens.tool_results").Should().Be(result.TokenBreakdown.ToolResults);
        activity.GetTagItem("tokenguard.tokens.other").Should().Be(result.TokenBreakdown.Other);
    }

    [Fact]
    public async Task ScriptedConversation_SetsPrepareStatusFromTheOutcome()
    {
        // Arrange
        using var capture = new TelemetryCapture();

        // Act
        await RunScriptedConversationAsync(NewContextName());

        // Assert
        capture.ActivitiesNamed(Prepare).Select(activity => activity.Status)
            .Should().Equal(ActivityStatusCode.Ok, ActivityStatusCode.Ok, ActivityStatusCode.Ok, ActivityStatusCode.Error);
    }

    [Fact]
    public async Task ScriptedConversation_WrapsEachStrategyCallInACompactActivityUnderPrepare()
    {
        // Arrange
        using var capture = new TelemetryCapture();

        // Act
        await RunScriptedConversationAsync(NewContextName());

        // Assert
        var prepares = capture.ActivitiesNamed(Prepare);
        var compacts = capture.ActivitiesNamed(Compact);
        compacts.Should().HaveCount(3);
        compacts.Select(activity => activity.Parent).Should().Equal(prepares.Skip(1));
        compacts.Should().OnlyContain(activity => nameof(TieredCompactionStrategy).Equals(activity.GetTagItem("tokenguard.strategy")));
        // The maximum of 100 leaves 95 estimated tokens after reserving the provider correction of +5.
        compacts.Select(activity => activity.GetTagItem("tokenguard.tokens.available")).Should().Equal(95, 95, 95);
        compacts.Select(activity => activity.GetTagItem("tokenguard.tokens.before")).Should().Equal(80, 110, 240);
        compacts.Select(activity => activity.GetTagItem("tokenguard.tokens.after")).Should().Equal(78, 108, 238);
        compacts.Should().OnlyContain(activity => 1.Equals(activity.GetTagItem("tokenguard.messages.affected")));
    }

    [Fact]
    public async Task ScriptedConversation_RecordsTheFailedSummarizerCallAsAnErrorActivityUnderCompact()
    {
        // Arrange
        using var capture = new TelemetryCapture();

        // Act
        await RunScriptedConversationAsync(NewContextName());

        // Assert
        var summarize = capture.ActivitiesNamed(Summarize).Should().ContainSingle().Subject;
        summarize.Parent.Should().BeSameAs(capture.ActivitiesNamed(Compact)[1]);
        summarize.GetTagItem("tokenguard.messages.count").Should().Be(3);
        summarize.GetTagItem("tokenguard.tokens.target").Should().Be(50);
        summarize.Status.Should().Be(ActivityStatusCode.Error);
        summarize.Events.Should().ContainSingle().Which.Name.Should().Be("exception");
        capture.ActivitiesNamed(Prepare)[2].Status.Should().Be(ActivityStatusCode.Ok);
    }

    [Fact]
    public async Task ScriptedConversation_RecordsEmergencyTruncationAsAnEventOnPrepare()
    {
        // Arrange
        using var capture = new TelemetryCapture();

        // Act
        await RunScriptedConversationAsync(NewContextName());

        // Assert
        var prepares = capture.ActivitiesNamed(Prepare);
        prepares[0].Events.Should().BeEmpty();
        prepares[1].Events.Should().BeEmpty();
        var truncation = prepares[2].Events.Should().ContainSingle().Subject;
        truncation.Name.Should().Be(TokenGuardDiagnostics.EmergencyTruncationEventName);
        truncation.Tags.Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, object?>("tokenguard.messages.dropped", 4));
        prepares[3].Events.Should().ContainSingle().Which.Tags.Single().Value.Should().Be(6);
    }

    [Fact]
    public async Task ScriptedConversation_RecordsEveryInstrument()
    {
        // Arrange
        using var capture = new TelemetryCapture();
        var contextName = NewContextName();

        // Act
        await RunScriptedConversationAsync(contextName);

        // Assert
        var prepareCounts = capture.MeasurementsOf(TokenGuardDiagnostics.PrepareCountInstrumentName, contextName);
        prepareCounts.Should().HaveCount(4).And.OnlyContain(m => m.Value == 1);
        prepareCounts.Select(m => m.Tag("tokenguard.outcome")).Should().Equal("Ready", "Compacted", "Compacted", "CompactionInsufficient");

        var prepareDurations = capture.MeasurementsOf(TokenGuardDiagnostics.PrepareDurationInstrumentName, contextName);
        prepareDurations.Should().HaveCount(4).And.OnlyContain(m => m.Unit == "s" && m.Value >= 0);
        prepareDurations.Select(m => m.Tag("tokenguard.outcome")).Should().Equal("Ready", "Compacted", "Compacted", "CompactionInsufficient");

        var compactionDurations = capture.MeasurementsOf(TokenGuardDiagnostics.CompactionDurationInstrumentName, contextName);
        compactionDurations.Should().HaveCount(3).And.OnlyContain(m => m.Unit == "s" && m.Value >= 0);
        compactionDurations.Should().OnlyContain(m => nameof(TieredCompactionStrategy).Equals(m.Tag("tokenguard.strategy")));

        var summarizationDurations = capture.MeasurementsOf(TokenGuardDiagnostics.SummarizationDurationInstrumentName, contextName);
        summarizationDurations.Should().ContainSingle().Which.Tag("tokenguard.result").Should().Be("failure");
        capture.MeasurementsOf(TokenGuardDiagnostics.SummarizationFailuresInstrumentName, contextName)
            .Should().ContainSingle().Which.Value.Should().Be(1);

        capture.MeasurementsOf(TokenGuardDiagnostics.TokenCountingDurationInstrumentName, contextName)
            .Should().HaveCount(4).And.OnlyContain(m => m.Unit == "s");

        var contextTokens = capture.MeasurementsOf(TokenGuardDiagnostics.ContextTokensInstrumentName, contextName);
        contextTokens.Select(m => m.Value).Should().Equal(20, 83, 35, 125);
        contextTokens.Select(m => m.Tag("tokenguard.outcome")).Should().Equal("Ready", "Compacted", "Compacted", "CompactionInsufficient");

        capture.MeasurementsOf(TokenGuardDiagnostics.CompactionTokensReclaimedInstrumentName, contextName)
            .Select(m => m.Value).Should().Equal(2, 80, 120);

        var messages = capture.MeasurementsOf(TokenGuardDiagnostics.CompactionMessagesInstrumentName, contextName);
        messages.Where(m => "masked".Equals(m.Tag("tokenguard.kind"))).Select(m => m.Value).Should().Equal(1, 1, 1);
        messages.Where(m => "dropped".Equals(m.Tag("tokenguard.kind"))).Select(m => m.Value).Should().Equal(4, 6);

        capture.MeasurementsOf(TokenGuardDiagnostics.EmergencyTruncationCountInstrumentName, contextName)
            .Should().HaveCount(2).And.OnlyContain(m => m.Value == 1);

        var errorRatio = capture.MeasurementsOf(TokenGuardDiagnostics.EstimateErrorRatioInstrumentName, contextName).Should().ContainSingle().Subject;
        errorRatio.Value.Should().BeApproximately(0.2, 1e-9);
        errorRatio.Unit.Should().Be("1");
    }

    [Fact]
    public async Task ScriptedConversation_TagsMetricsOnlyWithTheAllowedNames()
    {
        // Arrange
        using var capture = new TelemetryCapture();
        var contextName = NewContextName();
        string[] allowed =
        [
            "tokenguard.context.name", "tokenguard.strategy", "tokenguard.outcome", "tokenguard.kind", "tokenguard.result", "tokenguard.signal",
        ];

        // Act
        await RunScriptedConversationAsync(contextName);

        // Assert
        capture.Measurements.Should().NotBeEmpty();
        capture.Measurements.SelectMany(m => m.Tags.Keys).Distinct().Should().BeSubsetOf(allowed);
    }

    [Fact]
    public async Task SummarizerCall_WhenItSucceeds_RecordsASuccessDurationAndCountsSummarizedMessages()
    {
        // Arrange
        using var capture = new TelemetryCapture();
        var contextName = NewContextName();
        using var context = CreateContext(contextName, ScriptedSummarizer.Returning(new string('s', 10)), emergencyThreshold: null);
        context.AddUserMessage(Text('a', 40));
        await context.PrepareAsync();
        context.RecordModelResponse([new TextContent(Text('b', 40))]);
        context.AddUserMessage(Text('c', 30));

        // Act
        var result = await context.PrepareAsync();

        // Assert
        result.Outcome.Should().Be(PrepareOutcome.Compacted);
        capture.MeasurementsOf(TokenGuardDiagnostics.SummarizationDurationInstrumentName, contextName).Should().ContainSingle()
            .Which.Tag("tokenguard.result").Should().Be("success");
        capture.MeasurementsOf(TokenGuardDiagnostics.SummarizationFailuresInstrumentName, contextName).Should().BeEmpty();
        capture.MeasurementsOf(TokenGuardDiagnostics.CompactionMessagesInstrumentName, contextName)
            .Should().ContainSingle(m => "summarized".Equals(m.Tag("tokenguard.kind"))).Which.Value.Should().Be(1);
        capture.ActivitiesNamed(Summarize).Should().ContainSingle().Which.Status.Should().Be(ActivityStatusCode.Unset);
    }

    [Fact]
    public async Task PrepareAsync_WhenPinnedMessagesExceedMaxTokens_SetsErrorStatusOnThePrepareActivity()
    {
        // Arrange
        using var capture = new TelemetryCapture();
        var contextName = NewContextName();
        using var context = CreateContext(contextName, summarizer: null);
        context.SetSystemPrompt(Text('p', 120));

        // Act
        var act = () => context.PrepareAsync();

        // Assert
        await act.Should().ThrowAsync<PinnedTokenBudgetExceededException>();
        capture.ActivitiesNamed(Prepare).Should().ContainSingle().Which.Status.Should().Be(ActivityStatusCode.Error);
        capture.MeasurementsOf(TokenGuardDiagnostics.PrepareCountInstrumentName, contextName).Should().BeEmpty();
    }

    [Fact]
    public async Task PrepareAsync_WhenTheStrategyThrows_SetsErrorStatusOnThePrepareAndCompactActivities()
    {
        // Arrange
        using var capture = new TelemetryCapture();
        var failure = new InvalidOperationException("strategy failed");
        using var context = CreateContext(new StubCompactionStrategy((_, _) => throw failure));
        context.AddUserMessage(Text('a', 60));

        // Act
        var act = () => context.PrepareAsync();

        // Assert
        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(failure);
        var compact = capture.ActivitiesNamed(Compact).Should().ContainSingle().Subject;
        var prepare = capture.ActivitiesNamed(Prepare).Should().ContainSingle().Subject;
        compact.ParentSpanId.Should().Be(prepare.SpanId);
        compact.Status.Should().Be(ActivityStatusCode.Error);
        prepare.Status.Should().Be(ActivityStatusCode.Error);
    }

    [Fact]
    public async Task PrepareAsync_WhenTheStrategyIsCancelled_LeavesThePrepareAndCompactActivitiesWithoutAnErrorStatus()
    {
        // Arrange
        using var capture = new TelemetryCapture();
        using var context = CreateContext(new StubCompactionStrategy((_, _) => throw new OperationCanceledException()));
        context.AddUserMessage(Text('a', 60));

        // Act
        var act = () => context.PrepareAsync();

        // Assert
        await act.Should().ThrowAsync<OperationCanceledException>();
        capture.ActivitiesNamed(Compact).Should().ContainSingle().Which.Status.Should().Be(ActivityStatusCode.Unset);
        capture.ActivitiesNamed(Prepare).Should().ContainSingle().Which.Status.Should().Be(ActivityStatusCode.Unset);
    }

    [Fact]
    public async Task RecordModelResponse_WhenAMeterListenerThrows_DoesNotThrowAndStoresTheMessageOnce()
    {
        // Arrange
        var contextName = NewContextName();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == TokenGuardDiagnostics.MeterName && instrument.Name == "tokenguard.estimate.error_ratio")
                    meterListener.EnableMeasurementEvents(instrument);
            },
        };
        listener.SetMeasurementEventCallback<double>((_, _, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (contextName.Equals(tag.Value))
                    throw new InvalidOperationException("The meter listener failed.");
            }
        });
        listener.Start();
        using var context = CreateContext(contextName, summarizer: null);
        context.AddUserMessage(Text('a', 20));
        await context.PrepareAsync();

        // Act
        var act = () => context.RecordModelResponse([new TextContent(Text('b', 5))], providerInputTokens: 26);

        // Assert
        act.Should().NotThrow();
        context.History.Count(message => message.Role == MessageRole.Model).Should().Be(1);
    }

    [Fact]
    public async Task PrepareAsync_WithoutAnyListener_CreatesNoActivityAndLeavesInstrumentsDisabled()
    {
        // Arrange
        Activity? activitySeenByStrategy = new("placeholder");
        var strategy = new StubCompactionStrategy((messages, _) =>
        {
            activitySeenByStrategy = Activity.Current;
            return new CompactionResult(messages, 60, 60, 0, StubCompactionStrategy.Name);
        });
        var counter = new TimedTokenCounter(new TextLengthTokenCounter());
        using var context = new ConversationContext(
            CreateBudget(emergencyThreshold: 1.0), counter, strategy, new ConversationDiagnostics(NullLoggerFactory.Instance, NewContextName()));
        context.AddUserMessage(Text('a', 60));

        // Act
        await context.PrepareAsync();

        // Assert
        activitySeenByStrategy.Should().BeNull();
        TokenGuardTelemetry.ActivitySource.HasListeners().Should().BeFalse();
        TokenGuardTelemetry.PrepareDuration.Enabled.Should().BeFalse();
        TokenGuardTelemetry.TokenCountingDuration.Enabled.Should().BeFalse();
        counter.StopTiming().Should().Be(TimeSpan.Zero);
    }

    /// <summary>
    ///     Drives one conversation through a below-trigger call, a masking call, a failed summarization with emergency
    ///     truncation, and an over-budget call.
    /// </summary>
    /// <remarks>
    ///     The provider reports 25 tokens for the first payload of 20, so every later total carries a correction of 5. The
    ///     message estimates sum to 80, 110, and 240 before compaction and to 78, 30, and 120 after it.
    /// </remarks>
    /// <param name="contextName">The context name the conversation reports with.</param>
    /// <returns>A task that represents the asynchronous operation. The task result contains the outcome of each prepare call.</returns>
    internal static async Task<IReadOnlyList<PrepareOutcome>> RunScriptedConversationAsync(string contextName, ILoggerFactory? loggerFactory = null)
    {
        using var context = CreateContext(
            contextName, ScriptedSummarizer.Throwing(new TimeoutException("provider timed out")), loggerFactory: loggerFactory);
        var outcomes = new List<PrepareOutcome>();

        context.AddUserMessage(Text('a', 20));
        outcomes.Add((await context.PrepareAsync()).Outcome);

        context.RecordModelResponse([new ToolUseContent("call_1", "search", Text('q', 10))], providerInputTokens: 25);
        context.RecordToolResult("call_1", "search", Text('r', 40));
        context.RecordModelResponse([new TextContent(Text('b', 10))]);
        outcomes.Add((await context.PrepareAsync()).Outcome);

        context.AddUserMessage(Text('c', 30));
        outcomes.Add((await context.PrepareAsync()).Outcome);

        context.RecordModelResponse([new TextContent(Text('d', 10))]);
        context.AddUserMessage(Text('e', 120));
        outcomes.Add((await context.PrepareAsync()).Outcome);

        return outcomes;
    }

    [Fact]
    public void RecordToolResult_WhenTheResultIsShortened_CountsOneTruncationTaggedWithTheToolName()
    {
        // Arrange
        using var capture = new TelemetryCapture();
        var contextName = NewContextName();
        using var context = CreateLimitedContext(contextName, maxToolResultTokens: 300);

        // Act
        context.RecordToolResult("call_1", "search", string.Concat(Enumerable.Repeat("result line\n", 100)));

        // Assert
        var measurement = capture.MeasurementsOf(TokenGuardDiagnostics.ToolResultTruncatedInstrumentName, contextName)
            .Should().ContainSingle().Subject;
        measurement.Value.Should().Be(1);
        measurement.Unit.Should().Be("{result}");
        measurement.Tag("tokenguard.tool.name").Should().Be("search");
    }

    [Fact]
    public void RecordToolResult_WhenTheResultIsAtTheLimit_CountsNoTruncation()
    {
        // Arrange
        using var capture = new TelemetryCapture();
        var contextName = NewContextName();
        using var context = CreateLimitedContext(contextName, maxToolResultTokens: 300);

        // Act
        context.RecordToolResult("call_1", "search", Text('r', 300));

        // Assert
        capture.MeasurementsOf(TokenGuardDiagnostics.ToolResultTruncatedInstrumentName, contextName).Should().BeEmpty();
    }

    [Fact]
    public void RecordToolResult_WhenTheTruncationListenerThrows_DoesNotThrowAndStoresTheShortenedMessageOnce()
    {
        // Arrange
        var contextName = NewContextName();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == TokenGuardDiagnostics.MeterName && instrument.Name == "tokenguard.tool_result.truncated")
                    meterListener.EnableMeasurementEvents(instrument);
            },
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (contextName.Equals(tag.Value))
                    throw new InvalidOperationException("The meter listener failed.");
            }
        });
        listener.Start();
        using var context = CreateLimitedContext(contextName, maxToolResultTokens: 300);

        // Act
        var act = () => context.RecordToolResult("call_1", "search", string.Concat(Enumerable.Repeat("result line\n", 100)));

        // Assert
        act.Should().NotThrow();
        context.History.Should().ContainSingle().Which.TokenCount.Should().BeLessThanOrEqualTo(300);
    }

    private static ConversationContext CreateLimitedContext(string contextName, int maxToolResultTokens) =>
        new(CreateBudget(emergencyThreshold: 1.0), new TextLengthTokenCounter(), StubCompactionStrategy.Unchanged(),
            new ConversationDiagnostics(NullLoggerFactory.Instance, contextName), maxToolResultTokens);

    private static ConversationContext CreateContext(
        string contextName, IHistorySummarizer? summarizer, double? emergencyThreshold = 1.0, ILoggerFactory? loggerFactory = null)
    {
        var diagnostics = new ConversationDiagnostics(loggerFactory ?? NullLoggerFactory.Instance, contextName);
        var counter = new TimedTokenCounter(new TextLengthTokenCounter());
        var loggers = diagnostics.LoggerFactory;
        var summarization = summarizer is null
            ? null
            : new LlmSummarizationStrategy(
                summarizer, counter, new LlmSummarizationOptions(windowSize: 2, minSummaryTokens: 5, maxSummaryTokens: 50),
                loggers.CreateLogger<LlmSummarizationStrategy>(), diagnostics);
        var masking = new SlidingWindowOptions(windowSize: 1, protectedWindowFraction: 0.20, placeholderFormat: "[Tool result cleared — {0}, {1}]");
        var strategy = new TieredCompactionStrategy(
            counter, masking, summarization,
            loggers.CreateLogger<TieredCompactionStrategy>(), loggers.CreateLogger<SlidingWindowStrategy>());

        return new ConversationContext(CreateBudget(emergencyThreshold), counter, strategy, diagnostics);
    }

    private static ConversationContext CreateContext(ICompactionStrategy strategy) =>
        new(CreateBudget(emergencyThreshold: 1.0), new TextLengthTokenCounter(), strategy, new ConversationDiagnostics(NullLoggerFactory.Instance, NewContextName()));

    private static ContextBudget CreateBudget(double? emergencyThreshold) =>
        new(100, compactionThreshold: 0.5, emergencyThreshold: emergencyThreshold, overrunTolerance: 0.05);

    private static string NewContextName() => $"telemetry-{Guid.NewGuid():N}";

    private static string Text(char fill, int length) => new(fill, length);
}
