namespace Pathly.Core.Checking;

public enum Availability
{
    NotChecked,
    Checking,
    Found,
    Folder,
    Online,
    Missing,
    AccessDenied,
    AuthenticationRequired,
    InvalidPath,
    DriveUnavailable,
    NetworkUnavailable,
    TimedOut,
    Error,
}

/// <param name="Detail">Plain-language explanation shown to the user. Never contains a URL's query string.</param>
/// <param name="IsOnlineOnly">A cloud file whose content isn't on this PC. Reading it would download it, so only its details are used.</param>
/// <param name="IsSpecial">A link, or content that Windows stores in a special way.</param>
/// <param name="ContentType">For URLs: what the server says it is.</param>
/// <param name="RemoteName">For URLs: the file name suggested by the server or the address.</param>
public sealed record CheckResult(
    Availability Status, string? Detail = null, long? Size = null, DateTime? Modified = null, string? RemoteName = null, string? ContentType = null, bool IsOnlineOnly = false, bool IsSpecial = false);
