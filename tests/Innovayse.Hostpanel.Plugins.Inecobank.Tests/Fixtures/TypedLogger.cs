using Innovayse.Hostpanel.Plugins.Inecobank.Application;
using Microsoft.Extensions.Logging;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Tests.Fixtures;

/// <summary>
/// Presents a <see cref="CapturingLogger"/> as the typed logger the gateway asks for, so its lines land in one
/// list.
/// </summary>
internal sealed class TypedLogger : ILogger<InecobankPaymentGateway>
{
    /// <summary>The logger every call is forwarded to.</summary>
    private readonly CapturingLogger _inner;

    /// <summary>Initializes a new instance of the <see cref="TypedLogger"/> class.</summary>
    /// <param name="inner">The logger that keeps the lines.</param>
    public TypedLogger(CapturingLogger inner)
    {
        _inner = inner;
    }

    /// <inheritdoc/>
    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull
    {
        return _inner.BeginScope(state);
    }

    /// <inheritdoc/>
    public bool IsEnabled(LogLevel logLevel)
    {
        return _inner.IsEnabled(logLevel);
    }

    /// <inheritdoc/>
    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        _inner.Log(logLevel, eventId, state, exception, formatter);
    }
}
