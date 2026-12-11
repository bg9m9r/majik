namespace Majik.Core.Events;

/// <summary>An unsupported rules action must fault the running game even when
/// reached from a synchronous rules callback during event delivery.</summary>
internal sealed class UnsupportedGameActionException(string message) : NotSupportedException(message);
