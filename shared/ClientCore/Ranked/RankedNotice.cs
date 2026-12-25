using PrecisionArena.Protocol;

namespace PrecisionArena.ClientCore;

public enum RankedView
{
    Closed,
    SigningIn,
    Lobby,
    Round,
    Official,
    Problem,
}

public enum RankedResultProblem
{
    None,
    SaveFailed,
    Unconfirmed,
}

/// <summary>Only fixed, player-facing copy crosses from sign-in or connection failures to the view.</summary>
public sealed record RankedNotice(string Title, string Detail, bool Retry)
{
    public RankedResultProblem ResultProblem { get; init; }

    internal static readonly RankedNotice InvalidConfig =
        new("Ranked server configuration is missing or invalid.", "Check the ranked server file and try again.", true);

    internal static RankedNotice ForCode(string code) => code switch
    {
        RankedEnvironmentException.MissingRuntime =>
            new("Steam files are missing or incompatible.", "Check the game files and try again.", true),
        RankedEnvironmentException.SteamClosed or RankedSignInException.SignedOut =>
            new("Open Steam and sign in to play Ranked.", "Once you’re signed in, try again.", true),
        RankedEnvironmentException.AuthenticationUnavailable or RankedSignInException.TicketFailed or RankedErrorCodes.AuthFailed =>
            new("Steam authentication is unavailable.", "Check your Steam connection and try again.", true),
        RankedErrorCodes.Busy => new("Ranked server full.", "Try again later.", true),
        RankedErrorCodes.Blocked => new("Ranked access is blocked.", "You can still play practice rounds.", false),
        RankedErrorCodes.Replaced => new("Signed in elsewhere.", "Sign in again to play on this device.", true),
        RankedErrorCodes.ServerShutdown => new("Ranked server is stopping.", "Try again later.", true),
        RankedErrorCodes.VersionMismatch => new("Your game is out of date.", "Update the game to play Ranked.", false),
        RankedSignInException.PinMismatch =>
            new("The server key doesn’t match this build.", "Check that you have the correct build.", false),
        _ => new("Couldn’t reach the ranked server.", "Check your connection and try again.", true),
    };
}
