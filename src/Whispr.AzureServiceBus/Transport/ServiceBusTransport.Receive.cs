using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Whispr.AzureServiceBus.Transport;

/// <inheritdoc />
internal sealed partial class ServiceBusTransport
{
    // Well within the lock renewal duration of 5 minutes, after which a session that is still held loses its lock
    private static readonly TimeSpan MaxSessionHoldDuration = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<(string QueueName, string SessionId), long> _sessionStartTimestamps = new();

    public async ValueTask StartListener(
        string queueName,
        string[] topicNames,
        Func<SerializedEnvelope, CancellationToken, ValueTask> messageCallback,
        CancellationToken cancellationToken = default)
    {
        await CreateEntities(queueName, topicNames, requiresSession: false, cancellationToken);

        var processor = processorFactory.GetOrCreateProcessor(queueName, options.QueueConcurrencyLimit);

        processor.ProcessMessageAsync += args => ProcessMessage(args, messageCallback);
        processor.ProcessErrorAsync += ProcessError;

        await processor.StartProcessingAsync(cancellationToken);
    }

    public async ValueTask StartSessionListener(
        string queueName,
        string[] topicNames,
        Func<SerializedEnvelope, CancellationToken, ValueTask> messageCallback,
        CancellationToken cancellationToken = default)
    {
        await CreateEntities(queueName, topicNames, requiresSession: true, cancellationToken);

        var processor = processorFactory.GetOrCreateSessionProcessor(
            queueName,
            options.SessionConcurrencyLimit ?? options.QueueConcurrencyLimit,
            options.SessionIdleTimeout);

        processor.SessionInitializingAsync += SessionInitializing;
        processor.SessionClosingAsync += SessionClosing;
        processor.ProcessMessageAsync += args => ProcessSessionMessage(args, messageCallback);
        processor.ProcessErrorAsync += ProcessError;

        await processor.StartProcessingAsync(cancellationToken);
    }

    private async Task CreateEntities(string queueName, string[] topicNames, bool requiresSession, CancellationToken cancellationToken)
    {
        var subscriptionName = subscriptionNamingConvention.Format(queueName);
        await entityManager.CreateQueueIfNotExists(queueName, requiresSession, cancellationToken);
        foreach (var topicName in topicNames)
        {
            await entityManager.CreateTopicIfNotExists(topicName, cancellationToken);
            await entityManager.CreateSubscriptionIfNotExists(subscriptionName, topicName, queueName, cancellationToken);
        }
    }

    private Task SessionInitializing(ProcessSessionEventArgs args)
    {
        _sessionStartTimestamps[(args.EntityPath, args.SessionId)] = Stopwatch.GetTimestamp();
        return Task.CompletedTask;
    }

    private Task SessionClosing(ProcessSessionEventArgs args)
    {
        _sessionStartTimestamps.TryRemove((args.EntityPath, args.SessionId), out _);
        return Task.CompletedTask;
    }

    private async Task ProcessSessionMessage(
        ProcessSessionMessageEventArgs args,
        Func<SerializedEnvelope, CancellationToken, ValueTask> messageCallback)
    {
        await ProcessMessage(ReceivedMessage.From(args), messageCallback);

        // A busy session is released in time, so it is picked up again with a fresh lock and gives way to other sessions
        if (_sessionStartTimestamps.TryGetValue((args.EntityPath, args.SessionId), out var startTimestamp)
            && IsSessionHeldTooLong(Stopwatch.GetElapsedTime(startTimestamp)))
        {
            args.ReleaseSession();
        }
    }

    private async Task ProcessMessage(
        ProcessMessageEventArgs args,
        Func<SerializedEnvelope, CancellationToken, ValueTask> messageCallback)
    {
        // A prefetched message waits in the buffer without lock renewal. When its lock expired in the meantime, the
        // message was already released for redelivery, so processing it now would only process it twice.
        if (IsLockExpired(args.Message.LockedUntil, DateTimeOffset.UtcNow))
        {
            logger.LogWarning(
                "Skipping message with ID {MessageId} from queue {QueueName}: its lock expired at {LockedUntil} while waiting in the prefetch buffer",
                args.Message.MessageId,
                args.EntityPath,
                args.Message.LockedUntil);

            // Free prefetch credit by settling the message
            await AbandonQuietly(args);
            return;
        }

        await ProcessMessage(ReceivedMessage.From(args), messageCallback);
    }

    internal async Task ProcessMessage(
        ReceivedMessage args,
        Func<SerializedEnvelope, CancellationToken, ValueTask> messageCallback)
    {
        var messageType = args.Message.ApplicationProperties.TryGetValue(MessageTypePropertyName, out var messageTypeProperty)
            ? messageTypeProperty?.ToString()
            : null;

        if (messageType is null)
        {
            await args.DeadLetter(
                args.Message,
                "Missing message type",
                "The message type is missing from the application properties.",
                CancellationToken.None);

            return;
        }

        var messageBody = Encoding.UTF8.GetString(args.Message.Body);

        var serializedEnvelope = new SerializedEnvelope
        {
            Body = messageBody,
            MessageType = messageType,
            MessageId = args.Message.MessageId,
            CorrelationId = args.Message.CorrelationId,
            DeferredUntil = args.Message.ScheduledEnqueueTime != default ? args.Message.ScheduledEnqueueTime : null,
            SessionId = args.Message.SessionId,
        };

        try
        {
            // The args cancellation token is signaled when the processor is stopping
            await messageCallback(serializedEnvelope, args.CancellationToken);
        }
        catch (UnsupportedMessageTypeException ex)
        {
            logger.LogWarning(
                ex,
                "Dead-lettering message with ID {MessageId} from queue {QueueName}: unsupported message type {MessageType}",
                args.Message.MessageId,
                args.QueueName,
                messageType);

            // Retrying won't help, so dead-letter immediately instead of exhausting the max delivery count.
            await args.DeadLetter(args.Message, "Unsupported message type", ex.Message, CancellationToken.None);

            return;
        }
        catch (MessageDeserializationException ex)
        {
            logger.LogWarning(
                ex,
                "Dead-lettering message with ID {MessageId} from queue {QueueName}: failed to deserialize message type {MessageType}",
                args.Message.MessageId,
                args.QueueName,
                messageType);

            // The body won't change between deliveries, so retrying won't help either.
            await args.DeadLetter(args.Message, "Deserialization failed", ex.InnerException?.Message ?? ex.Message, CancellationToken.None);

            return;
        }
        catch (Exception ex)
        {
            var retryDelay = GetRetryDelay(args.Message.DeliveryCount, options.RetryBackoffBase, options.RetryBackoffMax);

            logger.LogError(
                ex,
                "Failed to process message with ID {MessageId} and correlation ID {CorrelationId} (delivery {DeliveryCount}), abandoning in {RetryDelay}",
                args.Message.MessageId,
                args.Message.CorrelationId,
                args.Message.DeliveryCount,
                retryDelay);

            // An abandoned message is made available for reprocessing immediately, so wait before abandoning it to
            // survive short outages of external dependencies. The processor keeps renewing the lock in the meantime.
            await DelayRetry(retryDelay, args.CancellationToken);

            var exceptionDetails = GetExceptionDetails(ex);
            await args.Abandon(args.Message, exceptionDetails, CancellationToken.None);

            return;
        }

        // Settle without cancellation, so a successfully handled message isn't reprocessed when the processor is stopping
        await args.Complete(args.Message, CancellationToken.None);
    }

    private static async Task AbandonQuietly(ProcessMessageEventArgs args)
    {
        try
        {
            await args.AbandonMessageAsync(args.Message, cancellationToken: CancellationToken.None);
        }
        catch (ServiceBusException)
        {
            // The lock is gone already, which releases the message just the same
        }
    }

    internal static bool IsLockExpired(DateTimeOffset lockedUntil, DateTimeOffset now)
    {
        // The lock expiry is set by the broker, so allow for clock skew and only skip when it clearly expired
        var clockSkewTolerance = TimeSpan.FromSeconds(5);
        return lockedUntil + clockSkewTolerance < now;
    }

    internal static bool IsSessionHeldTooLong(TimeSpan holdDuration)
        => holdDuration > MaxSessionHoldDuration;

    internal static TimeSpan GetRetryDelay(int deliveryCount, TimeSpan retryBackoffBase, TimeSpan retryBackoffMax)
    {
        if (retryBackoffBase <= TimeSpan.Zero)
            return TimeSpan.Zero;

        // Cap the exponent to prevent overflow, the result is capped by the max backoff anyway
        var exponent = Math.Clamp(deliveryCount - 1, 0, 16);
        var delayTicks = retryBackoffBase.Ticks << exponent;
        return delayTicks >= retryBackoffMax.Ticks ? retryBackoffMax : TimeSpan.FromTicks(delayTicks);
    }

    private static async Task DelayRetry(TimeSpan retryDelay, CancellationToken cancellationToken)
    {
        if (retryDelay <= TimeSpan.Zero)
            return;

        try
        {
            await Task.Delay(retryDelay, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The processor is stopping, abandon right away so the message can be picked up by another instance
        }
    }

    private static IDictionary<string, object> GetExceptionDetails(Exception exception)
    {
        return new Dictionary<string, object>
        {
            { "ExceptionType", exception.GetType().Name },
            { "ExceptionMessage", exception.Message },
            { "StackTrace", GetStackTrace(exception) },
        };

        string GetStackTrace(Exception ex)
        {
            // Official max is 32KB, so 16K-unicode chars (see https://learn.microsoft.com/en-us/azure/service-bus-messaging/service-bus-quotas)
            const int maxStackTraceLength = 4_000;

            if (string.IsNullOrWhiteSpace(ex.StackTrace))
                return string.Empty;

            return ex.StackTrace.Length > maxStackTraceLength
                ? ex.StackTrace[..maxStackTraceLength]
                : ex.StackTrace;
        }
    }

    private Task ProcessError(ProcessErrorEventArgs args)
    {
        // A session that lost its lock is picked up again, by this or another instance
        var logLevel = args.Exception is ServiceBusException { Reason: ServiceBusFailureReason.SessionLockLost }
            ? LogLevel.Warning
            : LogLevel.Error;

        logger.Log(
            logLevel,
            args.Exception,
            "Error processing message from queue {QueueName}: {ErrorMessage}",
            args.EntityPath,
            args.Exception.Message);

        return Task.CompletedTask;
    }

    public ValueTask StopListeners(CancellationToken cancellationToken = default)
        => processorFactory.StopAllProcessors(cancellationToken);
}
