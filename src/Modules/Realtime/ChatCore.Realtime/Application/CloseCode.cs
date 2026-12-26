namespace ChatCore.Realtime.Application;

/// <summary>Close codes of realtime-protocol §13.</summary>
internal enum CloseCode
{
    Normal = 1000,
    GoingAway = 1001,
    TooLarge = 1009,
    InternalError = 1011,
    InvalidTicket = 4001,
    Replaced = 4002,
    SessionEnded = 4003,
    SlowConsumer = 4008,
    UnsupportedVersion = 4009,
    RateLimited = 4029,
    ProtocolViolation = 4400,
}
