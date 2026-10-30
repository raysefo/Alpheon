using Alpheon.Domain;

namespace Alpheon.Application;

public sealed record ConnectExchangeTestnetCommand(Guid WorkspaceId, string UserId, string Provider, string AccountLabel, MarketType MarketType, string ApiKey, string ApiSecret);
public sealed record ExchangeConnectionSummary(Guid Id, string Provider, string AccountLabel, ExchangeEnvironment Environment, MarketType MarketType, ExchangeHealthState HealthState, DateTimeOffset? LastValidatedAt, DateTimeOffset? LastSuccessfulCallAt, IReadOnlyList<string> Capabilities);

public interface IExchangeConnectionService
{
    Task<ExchangeConnectionSummary> ConnectTestnetAsync(ConnectExchangeTestnetCommand command, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ExchangeConnectionSummary>> ListAsync(Guid workspaceId, string userId, CancellationToken cancellationToken = default);
    Task<ExchangeConnectionSummary> ValidateAsync(Guid workspaceId, string userId, Guid connectionId, CancellationToken cancellationToken = default);
    Task RevokeAsync(Guid workspaceId, string userId, Guid connectionId, CancellationToken cancellationToken = default);
}
