using FluentAssertions;
using Microsoft.Extensions.Logging;
using TokenGuard.Core;
using TokenGuard.Core.Abstractions;
using TokenGuard.Core.Diagnostics;
using TokenGuard.Core.Models;
using TokenGuard.Tests.Diagnostics;

namespace TokenGuard.Tests.Core;

[Collection(TelemetryCollection.Name)]
public sealed class ConversationContextConversationIdTests
{
    [Fact]
    public async Task ConversationId_ReadBeforeTheFirstPrepare_IsTheSameOnEveryRead()
    {
        // Arrange
        using var context = CreateContext(new CapturingLoggerFactory(), StubCompactionStrategy.Unchanged());

        // Act
        var beforePrepare = context.ConversationId;
        var secondRead = context.ConversationId;
        context.AddUserMessage(new string('a', 20));
        await context.PrepareAsync();
        var afterPrepare = context.ConversationId;

        // Assert
        beforePrepare.Should().NotBeNullOrEmpty();
        secondRead.Should().Be(beforePrepare);
        afterPrepare.Should().Be(beforePrepare);
    }

    [Fact]
    public async Task ConversationId_EqualsThePrepareActivityTagAndTheLogScopeConversationId()
    {
        // Arrange
        using var capture = new TelemetryCapture();
        var logs = new CapturingLoggerFactory();
        using var context = CreateContext(logs, new ScopeProbeStrategy(logs.CreateLogger("Probe")));
        context.AddUserMessage(new string('a', 60));

        // Act
        await context.PrepareAsync();

        // Assert
        var prepare = capture.ActivitiesNamed("tokenguard.prepare").Should().ContainSingle().Subject;
        prepare.GetTagItem("tokenguard.conversation.id").Should().Be(context.ConversationId);
        var strategyRecord = logs.Records.Should().ContainSingle(record => record.Category == "Probe").Subject;
        strategyRecord.Scope.Should().Contain(new KeyValuePair<string, object?>("ConversationId", context.ConversationId));
    }

    private static ConversationContext CreateContext(ILoggerFactory logs, ICompactionStrategy strategy)
    {
        var budget = new ContextBudget(100, compactionThreshold: 0.5, emergencyThreshold: 1.0, overrunTolerance: 0.05);
        var diagnostics = new ConversationDiagnostics(logs, $"conversation-id-{Guid.NewGuid():N}");
        return new ConversationContext(budget, new TextLengthTokenCounter(), strategy, diagnostics);
    }

    private sealed class ScopeProbeStrategy(ILogger logger) : ICompactionStrategy
    {
        public Task<CompactionResult> CompactAsync(
            IReadOnlyList<ContextMessage> messages, int availableTokens, CancellationToken cancellationToken = default)
        {
            logger.LogDebug("strategy ran");
            return Task.FromResult(new CompactionResult(messages, 0, 0, 0, nameof(ScopeProbeStrategy)));
        }
    }
}
