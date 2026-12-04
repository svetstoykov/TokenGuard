using TokenGuard.Core.Enums;
using TokenGuard.Core.Models;
using TokenGuard.Core.Models.Content;

namespace TokenGuard.Core.Abstractions;

/// <summary>
/// Represents the state of one LLM conversation, tracking the full message history and preparing
/// the next request payload on demand.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="IConversationContext"/> is the primary abstraction callers use to advance a conversation
/// without manually managing token limits, system prompts, tool results, or compaction behaviour.
/// The concrete implementation is <see cref="ConversationContext"/>, and instances
/// should be obtained from <see cref="IConversationContextFactory"/> rather than constructed directly
/// when dependency injection is in use.
/// </para>
/// <para>
/// Messages are recorded as they occur — user input via <see cref="AddUserMessage"/>, model replies
/// via <see cref="RecordModelResponse"/>, and tool outputs via <see cref="RecordToolResult"/>. The
/// underlying history is kept intact across all recording operations. Compaction is evaluated lazily
/// and only when <see cref="PrepareAsync"/> is called.
/// </para>
/// <para>
/// A context is scoped to a single conversation. Dispose it when the conversation ends to release the
/// history buffer. Implementations must throw <see cref="ObjectDisposedException"/> from all members
/// after disposal.
/// </para>
/// <para>
/// A conversation context is <b>not</b> safe for concurrent use; it supports one caller at a time. Recording methods and
/// <see cref="PrepareAsync"/> mutate internal history and counters without synchronization. Do not call
/// members of one instance from multiple threads at the same time; if a conversation is driven from
/// multiple threads, the caller must serialize access externally. Separate contexts are independent of each
/// other and can be used concurrently.
/// </para>
/// <para>
/// Overlapping calls are detected on a best-effort basis. A recording call or a <see cref="PrepareAsync"/> call that
/// starts while another one on the same instance is still running throws <see cref="InvalidOperationException"/>;
/// it does not wait. A <see cref="PrepareAsync"/> call is running until its task completes. Calls from several threads
/// that happen not to overlap pass the check, so passing it is not proof of correct use. The case most likely to hit
/// this rule is running parallel tool calls and calling <see cref="RecordToolResult"/> from each one: run the tools in
/// parallel and record their results one after another.
/// </para>
/// </remarks>
public interface IConversationContext : IDisposable
{
    /// <summary>
    /// Gets the identifier of this conversation.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The value is an opaque string, assigned when the context is created and the same for the life of the context, so it
    /// can be read before the first <see cref="PrepareAsync"/> call. Each context gets its own value.
    /// </para>
    /// <para>
    /// It is the same value the context writes as <c>ConversationId</c> in its log records and as the
    /// <c>tokenguard.conversation.id</c> tag of its <c>tokenguard.prepare</c> activity. Use it to correlate those records
    /// with your own.
    /// </para>
    /// </remarks>
    /// <exception cref="ObjectDisposedException">Thrown when the context has been disposed.</exception>
    string ConversationId { get; }

    /// <summary>
    /// Gets the full conversation history exactly as it has been recorded.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is a live, read-only view of the internal history. New messages recorded through this
    /// instance appear here immediately.
    /// </para>
    /// <para>
    /// This property is useful for inspection, logging, and debugging. It is not the same as the
    /// request payload returned by <see cref="PrepareAsync"/>, which may reflect a compacted subset.
    /// </para>
    /// </remarks>
    IReadOnlyList<ContextMessage> History { get; }

    /// <summary>
    /// Sets the system message for the conversation.
    /// </summary>
    /// <param name="text">The system prompt text.</param>
    /// <remarks>
    /// <para>
    /// A context stores at most one system message. If one already exists, this method replaces it
    /// in place rather than appending a second entry.
    /// </para>
    /// <para>
    /// The system message is kept at the front of the history and is preserved separately during
    /// compaction so that every prepared request continues to carry the active instructions.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">Thrown when <paramref name="text"/> is null or whitespace.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the call starts while a recording call or a <see cref="PrepareAsync"/> call on this context is still
    /// running. The detection is best effort.
    /// </exception>
    void SetSystemPrompt(string text);

    /// <summary>
    /// Appends a pinned message to the conversation history.
    /// </summary>
    /// <param name="role">The participant role that produced the message.</param>
    /// <param name="text">The plain-text payload to record.</param>
    /// <remarks>
    /// Pinned messages are excluded from compaction and emergency truncation, and stay between the surviving messages
    /// they were recorded between. A pinned message recorded inside a tool exchange is placed before the model message
    /// that carries the tool calls.
    /// Use this for durable instructions, constraints, or definitions that must always survive in the prepared payload.
    /// </remarks>
    /// <exception cref="ArgumentException">Thrown when <paramref name="text"/> is null or whitespace.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the call starts while a recording call or a <see cref="PrepareAsync"/> call on this context is still
    /// running. The detection is best effort.
    /// </exception>
    void AddPinnedMessage(MessageRole role, string text);

    /// <summary>
    /// Appends a pinned multi-segment message to the conversation history.
    /// </summary>
    /// <param name="role">The participant role that produced the message.</param>
    /// <param name="content">The ordered content segments that make up the pinned message payload.</param>
    /// <remarks>
    /// This overload preserves richer content layouts such as mixed text and tool-use segments while still ensuring the
    /// recorded message cannot be masked or dropped by later preparation steps.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="content"/> is null.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="content"/> contains no segments.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the call starts while a recording call or a <see cref="PrepareAsync"/> call on this context is still
    /// running. The detection is best effort.
    /// </exception>
    void AddPinnedMessage(MessageRole role, IEnumerable<ContentSegment> content);

    /// <summary>
    /// Appends a user message to the conversation history.
    /// </summary>
    /// <param name="text">The user message text.</param>
    /// <remarks>
    /// This method records the message as a new user turn and does not trigger compaction.
    /// Compaction is evaluated only when <see cref="PrepareAsync"/> is called.
    /// </remarks>
    /// <exception cref="ArgumentException">Thrown when <paramref name="text"/> is null or whitespace.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the call starts while a recording call or a <see cref="PrepareAsync"/> call on this context is still
    /// running. The detection is best effort.
    /// </exception>
    void AddUserMessage(string text);

    /// <summary>
    /// Records the model response as the next message in the conversation history.
    /// </summary>
    /// <param name="content">
    /// The content segments returned by the model. This can contain plain text, tool-use requests,
    /// or any other supported segment types for a model turn.
    /// </param>
    /// <param name="providerInputTokens">
    /// The exact input token count reported by the provider for the request that produced this
    /// response. When supplied, this value is used to correct future token estimates so
    /// <see cref="PrepareAsync"/> can stay aligned with the provider's actual counting behaviour.
    /// <see langword="null"/> or a value of zero or less means the provider reported no usage, and the correction
    /// already in use stays in place.
    /// </param>
    /// <remarks>
    /// <para>
    /// Call this after each model response is received. The response is stored as a single
    /// <see cref="ContextMessage"/> with role <see cref="Enums.MessageRole.Model"/>, even when it
    /// spans multiple content segments.
    /// </para>
    /// <para>
    /// When <paramref name="providerInputTokens"/> is provided, the context compares the provider's
    /// count with the summed message estimates of its most recently prepared payload and stores the difference as the
    /// provider correction. That correction is applied to every later <see cref="PrepareAsync"/> call, including calls
    /// that compact, until the next provider report replaces it. <see cref="PrepareResult.TokensAfterCompaction"/>
    /// describes how it is scaled to a smaller payload.
    /// </para>
    /// <para>
    /// A reply with no segments, one with no text and no tool call, is not recorded: the call throws
    /// <see cref="ArgumentException"/> and the history stays as it was. Check the segments before calling, and retry the
    /// model call or stop the loop when there are none.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="content"/> is null.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="content"/> contains no segments.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the call starts while a recording call or a <see cref="PrepareAsync"/> call on this context is still
    /// running. The detection is best effort.
    /// </exception>
    void RecordModelResponse(IEnumerable<ContentSegment> content, int? providerInputTokens = null);

    /// <summary>
    /// Records the result of one tool execution.
    /// </summary>
    /// <param name="toolCallId">The tool call identifier this result corresponds to.</param>
    /// <param name="toolName">The name of the tool that produced this result.</param>
    /// <param name="content">The tool output payload.</param>
    /// <remarks>
    /// <para>
    /// Call this once for each tool invocation requested by the model. The result is stored as a
    /// single <see cref="ContextMessage"/> with role <see cref="Enums.MessageRole.Tool"/> so
    /// later requests preserve the full tool call chain.
    /// </para>
    /// <para>
    /// A result whose estimated tokens are above the configuration's
    /// <see cref="ConversationContextConfiguration.MaxToolResultTokens"/> is stored shortened: whole lines from its start
    /// and its end, about half of the limit each, with a notice in place of the omitted middle that states how many lines
    /// were left out and asks the model to call the tool again with a narrower request. Text with one line, or whose first
    /// or last line alone is longer than its half, is cut by characters without splitting a surrogate pair. The stored
    /// estimate is at or under the limit, except that a limit smaller than the notice stores the notice alone. A result at
    /// or under the limit is stored as given. The context does not keep the full text of a shortened result.
    /// </para>
    /// <para>
    /// This method only records the result. It does not validate that <paramref name="toolCallId"/>
    /// corresponds to a previously recorded <see cref="ToolUseContent"/> segment.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="toolCallId"/> or <paramref name="toolName"/> is null or whitespace.
    /// </exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="content"/> is null.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the call starts while a recording call or a <see cref="PrepareAsync"/> call on this context is still
    /// running. The detection is best effort.
    /// </exception>
    void RecordToolResult(string toolCallId, string toolName, string content);

    /// <summary>
    /// Builds the message list to send for the next LLM request.
    /// </summary>
    /// <param name="cancellationToken">
    /// A token that can cancel asynchronous compaction before the prepared list is produced.
    /// </param>
    /// <returns>
    /// A task that resolves to a <see cref="Models.PrepareResult"/> containing the prepared messages
    /// and metadata describing what happened during preparation.
    /// </returns>
    /// <remarks>
    /// <para>
    /// This is the main read operation of the context. Await it immediately before every provider
    /// request. Use <see cref="Models.PrepareResult.Messages"/> for the list that should be sent to the model.
    /// </para>
    /// <para>
    /// If the estimated token total is below the compaction trigger, the current history is returned
    /// directly with <see cref="Models.PrepareResult.Outcome"/> set to <see cref="Enums.PrepareOutcome.Ready"/>.
    /// A context with no recorded messages therefore returns an empty <see cref="Enums.PrepareOutcome.Ready"/> list;
    /// record at least one user message before the first model call.
    /// If the trigger is reached, the configured compaction strategy is awaited to produce a smaller list.
    /// Pinned messages are handled specially: they are excluded from the compactable set, their token cost
    /// is added to the reserved budget passed into the compaction strategy, and they are put back between
    /// the surviving messages they were recorded between after compaction finishes.
    /// </para>
    /// <para>
    /// Calling this method does not modify <see cref="History"/>. It only determines what subset or
    /// representation of that history should be sent next.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the call starts while a recording call or a <see cref="PrepareAsync"/> call on this context is still
    /// running. The detection is best effort. The exception is reported through the returned task.
    /// </exception>
    Task<PrepareResult> PrepareAsync(CancellationToken cancellationToken = default);
}
