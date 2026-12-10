namespace Whispr;

/// <summary>
/// Declares another message type name for a message, f.e. its full name before the message was moved to another
/// namespace or assembly, so messages that are still in transit with that name are dispatched to its handlers.
/// </summary>
/// <remarks>
/// <para>
/// Whispr identifies a message by the full name of its type. Moving a message to another namespace changes that name,
/// which would leave messages in an outbox, a queue or published by a service running the old code unhandled.
/// A handler accepts a message with the full name of the message type or one of its aliases.
/// </para>
/// <para>
/// Set <see cref="PublishAsAlias"/> while services running the old code still consume the message, so they keep
/// receiving the name they know. Once every service runs the new code, remove <see cref="PublishAsAlias"/> to publish
/// the new name, and remove the attribute once no message with the old name is left in transit.
/// </para>
/// <para>
/// The alias doesn't change topic names: a topic naming convention that includes the namespace still yields another
/// topic for a moved message.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class MessageTypeAliasAttribute : Attribute
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MessageTypeAliasAttribute"/> class.
    /// </summary>
    /// <param name="alias">The other message type name, f.e. the full name the message type had before it was moved.</param>
    public MessageTypeAliasAttribute(string alias)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(alias);
        Alias = alias;
    }

    /// <summary>
    /// The other message type name.
    /// </summary>
    public string Alias { get; }

    /// <summary>
    /// When <c>true</c>, the message is published with this alias as its message type name instead of the full name
    /// of its type. At most one alias of a message type can set this.
    /// </summary>
    public bool PublishAsAlias { get; set; }
}
