using System.Diagnostics;

namespace Whispr.Diagnostics.Scopes;

internal sealed class SendScope(Activity activity) : IDisposable
{
    private bool _disposed;

    public const string ActivityName = "Whispr.Send";

    public SendScope WithBusName(string busName)
    {
        activity.SetTag(TagNames.BusName, busName);
        return this;
    }
    
    public SendScope WithTopicName(string topicName)
    {
        activity.SetTag(TagNames.TopicName, topicName);
        return this;
    }

    public SendScope WithEnvelope(SerializedEnvelope envelope)
    {
        activity.DisplayName = $"Sending {envelope.MessageType}";
        activity.SetTag(TagNames.MessageId, envelope.MessageId);
        activity.SetTag(TagNames.MessageType, envelope.MessageType);
        activity.SetTag(TagNames.SessionId, envelope.SessionId);
        return this;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        activity.Dispose();
        _disposed = true;
    }
}
