namespace Whispr.IntegrationTests.TestInfrastructure.Messages;

public sealed record PerchTaken(int Sequence, int Failures = 0);
