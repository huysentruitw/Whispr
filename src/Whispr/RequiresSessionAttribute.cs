namespace Whispr;

/// <summary>
/// Marks a message handler as requiring sessions. The messages of a session are handled one at a time, in the order
/// the transport received them, while different sessions are handled in parallel.
/// </summary>
/// <remarks>
/// Every message for the handler must be published with <see cref="PublishOptions.InSession"/>. The queue of the
/// handler is created for sessions, which can't be changed for an existing queue.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class RequiresSessionAttribute : Attribute;
