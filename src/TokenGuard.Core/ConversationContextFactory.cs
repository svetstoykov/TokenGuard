using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TokenGuard.Core.Abstractions;
using TokenGuard.Core.Configuration;
using TokenGuard.Core.Diagnostics;
using TokenGuard.Core.Models;
using TokenGuard.Core.TokenCounting;

namespace TokenGuard.Core;

/// <summary>
/// Creates fresh <see cref="IConversationContext"/> instances from one default configuration and optional named profiles.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ConversationContextFactory"/> is TokenGuard's manual-construction entry point for applications that do
/// not use dependency injection. Supply a default <see cref="ConversationContextConfiguration"/> at construction time,
/// then call <see cref="Create()"/> to obtain a new conversation state object for each session.
/// </para>
/// <para>
/// The factory remains mutable only for named profiles through <see cref="AddNamed(string, ConversationContextConfiguration)"/>.
/// The default profile is supplied through the constructor. Each create call constructs a fresh strategy instance so no
/// per-conversation state is shared across calls. Custom counters are shared across contexts.
/// </para>
/// <para>
/// Dependency injection remains the strongly encouraged path. When a container is available, prefer
/// <c>AddConversationContext(...)</c> and consume <see cref="IConversationContextFactory"/> instead of constructing
/// this type manually.
/// </para>
/// </remarks>
public sealed class ConversationContextFactory : IConversationContextFactory
{
    private readonly ConversationContextConfiguration _default;
    private readonly Dictionary<string, ConversationContextConfiguration> _named;
    private readonly ILoggerFactory? _fallbackLoggerFactory;

    /// <summary>
    /// Initialises a new <see cref="ConversationContextFactory"/> with the supplied default configuration.
    /// </summary>
    /// <param name="config">
    /// The immutable configuration recipe used for <see cref="Create()"/> calls.
    /// </param>
    /// <remarks>
    /// The default configuration is identical to the library default profile when <paramref name="config"/> comes from
    /// <see cref="ConversationConfigBuilder.Default(int)"/>. Additional named profiles can be attached later with
    /// <see cref="AddNamed(string, ConversationContextConfiguration)"/>.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="config"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when the budget of <paramref name="config"/> is the uninitialized <see langword="default"/> value of
    /// <see cref="ContextBudget"/>.
    /// </exception>
    public ConversationContextFactory(ConversationContextConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        ThrowIfBudgetIsUninitialized(config, nameof(config));
        this._default = config;
        this._named = new Dictionary<string, ConversationContextConfiguration>(StringComparer.Ordinal);
    }

    /// <summary>
    ///     Initializes a new instance of the <see cref="ConversationContextFactory" /> class that shares the
    ///     configurations of another factory and adds a fallback logger factory.
    /// </summary>
    /// <param name="source">The factory whose default and named configurations are shared. Cannot be <see langword="null" />.</param>
    /// <param name="fallbackLoggerFactory">
    ///     The logger factory used for configurations that name none, or <see langword="null" /> to write no log records
    ///     for those configurations.
    /// </param>
    internal ConversationContextFactory(ConversationContextFactory source, ILoggerFactory? fallbackLoggerFactory)
    {
        ArgumentNullException.ThrowIfNull(source);

        this._default = source._default;
        this._named = source._named;
        this._fallbackLoggerFactory = fallbackLoggerFactory;
    }

    /// <summary>
    /// Registers a named configuration that can later be retrieved via <see cref="Create(string)"/>.
    /// </summary>
    /// <param name="name">
    /// The name to associate with the configuration. Names are compared using ordinal string
    /// comparison. Registering a name more than once replaces the previous entry.
    /// </param>
    /// <param name="config">
    /// The immutable configuration recipe to store. Typically produced by
    /// <see cref="ConversationConfigBuilder.Build"/>.
    /// </param>
    /// <returns>This factory instance, enabling fluent chaining of multiple <see cref="AddNamed"/> calls.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="name"/> or <paramref name="config"/> is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when the budget of <paramref name="config"/> is the uninitialized <see langword="default"/> value of
    /// <see cref="ContextBudget"/>.
    /// </exception>
    public ConversationContextFactory AddNamed(string name, ConversationContextConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(config);
        ThrowIfBudgetIsUninitialized(config, nameof(config));
        this._named[name] = config;
        return this;
    }

    /// <summary>
    /// Creates a new <see cref="IConversationContext"/> using the default configuration.
    /// </summary>
    /// <returns>
    /// A fresh, independent context instance. The caller is responsible for disposing it when the
    /// conversation ends.
    /// </returns>
    /// <remarks>
    /// Each call returns a distinct instance that shares no history or state with any other context
    /// produced by this factory. Each call constructs a default counter or wraps the shared custom counter in timing
    /// instrumentation, and invokes the configured strategy delegate.
    /// </remarks>
    public IConversationContext Create() => this.CreateContext(this._default, ConversationDiagnostics.DefaultContextName);

    /// <summary>
    /// Creates a new <see cref="IConversationContext"/> using a previously registered named configuration.
    /// </summary>
    /// <param name="name">
    /// The name used when the configuration was registered via <see cref="AddNamed"/>. Names are
    /// compared using ordinal string comparison.
    /// </param>
    /// <returns>
    /// A fresh, independent context instance built from the named configuration. The caller is
    /// responsible for disposing it when the conversation ends.
    /// </returns>
    /// <remarks>
    /// Each call returns a distinct instance that shares no history or state with any other context
    /// produced by this factory, even when the same name is supplied repeatedly. Each call constructs a default counter
    /// or wraps the shared custom counter in timing instrumentation, and invokes the configured strategy delegate.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no configuration has been registered under <paramref name="name"/>. The exception
    /// message includes the requested name to aid diagnosis.
    /// </exception>
    public IConversationContext Create(string name)
    {
        if (!this._named.TryGetValue(name, out var config))
            throw new InvalidOperationException($"No configuration registered for context name '{name}'.");

        return this.CreateContext(config, name);
    }

    private ConversationContext CreateContext(ConversationContextConfiguration config, string contextName)
    {
        var loggerFactory = config.LoggerFactory ?? this._fallbackLoggerFactory ?? NullLoggerFactory.Instance;
        var diagnostics = new ConversationDiagnostics(loggerFactory, contextName);
        var counter = new TimedTokenCounter(config.TokenCounter ?? new EstimatedTokenCounter());
        var strategy = config.CustomStrategyFactory is { } createCustom
            ? createCustom(new CompactionStrategyContext(counter, diagnostics.LoggerFactory, diagnostics.ContextName))
            : config.DiagnosticStrategyFactory is { } createWithDiagnostics
            ? createWithDiagnostics(counter, diagnostics)
            : config.StrategyFactory(counter);

        return new ConversationContext(config.Budget, counter, strategy, diagnostics, config.MaxToolResultTokens);
    }

    private static void ThrowIfBudgetIsUninitialized(ConversationContextConfiguration config, string paramName)
    {
        if (!config.Budget.IsInitialized)
        {
            throw new ArgumentException(
                "The configuration budget was not initialized. "
                + "Create it with the ContextBudget constructor or ContextBudget.For(...) instead of default(ContextBudget).",
                paramName);
        }
    }
}
