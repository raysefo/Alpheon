namespace Alpheon.Application;

public enum ExchangeConnectionFailureCode
{
    CredentialsRejected,
    TradePermissionMissing,
    WithdrawalPermissionPresent,
    PositionModeUnverified,
    OneWayModeRequired,
    ProviderUnavailable,
    MarketUnsupported,
    PermissionsUnverified,
    ConnectionChanged,
    MarketUnverified
}

// Code-only exception: no provider payload, URL, key or arbitrary customer-facing message.
public sealed class ExchangeConnectionFailure(ExchangeConnectionFailureCode code)
    : InvalidOperationException("Exchange connection validation failed.")
{
    public ExchangeConnectionFailureCode Code { get; } = code;
}
