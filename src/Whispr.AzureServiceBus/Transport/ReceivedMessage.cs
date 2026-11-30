namespace Whispr.AzureServiceBus.Transport;

/// <summary>
/// A received message, with the settlement actions of the processor that received it.
/// </summary>
internal sealed record ReceivedMessage(
    ServiceBusReceivedMessage Message,
    string QueueName,
    CancellationToken CancellationToken,
    Func<ServiceBusReceivedMessage, CancellationToken, Task> Complete,
    Func<ServiceBusReceivedMessage, IDictionary<string, object>, CancellationToken, Task> Abandon,
    Func<ServiceBusReceivedMessage, string, string, CancellationToken, Task> DeadLetter)
{
    public static ReceivedMessage From(ProcessMessageEventArgs args)
        => new(args.Message, args.EntityPath, args.CancellationToken, args.CompleteMessageAsync, args.AbandonMessageAsync, args.DeadLetterMessageAsync);

    public static ReceivedMessage From(ProcessSessionMessageEventArgs args)
        => new(args.Message, args.EntityPath, args.CancellationToken, args.CompleteMessageAsync, args.AbandonMessageAsync, args.DeadLetterMessageAsync);
}
