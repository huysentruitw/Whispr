using System.Collections.Concurrent;
using System.Reflection;

namespace Whispr.Bus;

/// <summary>
/// Resolves the message type names of a message type, taking its <see cref="MessageTypeAliasAttribute"/>s into account.
/// </summary>
internal static class MessageTypeNames
{
    private static readonly ConcurrentDictionary<Type, string> PublishNames = new();

    /// <summary>
    /// Gets the name a message of the given type is published with: the alias marked with
    /// <see cref="MessageTypeAliasAttribute.PublishAsAlias"/>, or else the full name of the type.
    /// </summary>
    public static string GetPublishName(Type messageType)
        => PublishNames.GetOrAdd(messageType, CreatePublishName);

    /// <summary>
    /// Gets the names a message of the given type is accepted with: the full name of the type and its aliases.
    /// </summary>
    public static IEnumerable<string> GetAcceptedNames(Type messageType)
        => GetAliases(messageType)
            .Select(x => x.Alias)
            .Prepend(GetFullName(messageType))
            .Distinct(StringComparer.Ordinal);

    /// <summary>
    /// Creates a lookup of the message types of a handler by every name they're accepted with.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Two message types of the handler share a name, or a message type has more than one publish alias.
    /// </exception>
    public static IReadOnlyDictionary<string, Type> CreateLookup(Type handlerType, IEnumerable<Type> messageTypes)
    {
        var lookup = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach (var messageType in messageTypes)
        {
            // Validates the aliases, so a message type with more than one publish alias fails at startup
            _ = GetPublishName(messageType);

            foreach (var name in GetAcceptedNames(messageType))
            {
                if (lookup.TryGetValue(name, out var existingMessageType) && existingMessageType != messageType)
                    throw new InvalidOperationException(
                        $"Handler: {handlerType} handles message types: {existingMessageType} and {messageType}, which share message type name: {name}");

                lookup[name] = messageType;
            }
        }

        return lookup;
    }

    private static string CreatePublishName(Type messageType)
    {
        var publishAliases = GetAliases(messageType)
            .Where(x => x.PublishAsAlias)
            .ToArray();

        return publishAliases.Length switch
        {
            0 => GetFullName(messageType),
            1 => publishAliases[0].Alias,
            _ => throw new InvalidOperationException(
                $"Message type: {messageType} has more than one {nameof(MessageTypeAliasAttribute)} with {nameof(MessageTypeAliasAttribute.PublishAsAlias)} set"),
        };
    }

    private static IEnumerable<MessageTypeAliasAttribute> GetAliases(Type messageType)
        => messageType.GetCustomAttributes<MessageTypeAliasAttribute>(inherit: false);

    private static string GetFullName(Type messageType)
        => messageType.FullName ?? throw new InvalidOperationException("Message type must have a full name");
}
