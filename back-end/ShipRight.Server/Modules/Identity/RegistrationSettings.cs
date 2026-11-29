namespace ShipRight.Modules.Identity;

/// <summary>Who may create an account in a cloud deployment.</summary>
public enum RegistrationMode
{
    /// <summary>Anyone who reaches the sign-up screen. The historical behaviour.</summary>
    Open,

    /// <summary>Open only while the deployment has no account at all, so the operator can claim it.</summary>
    FirstUser,

    /// <summary>No public sign-up. People join through the Team screen only.</summary>
    Closed,
}

/// <summary>
/// How a cloud deployment treats public registration, read from <c>SHIPRIGHT__REGISTRATION</c>. Unset keeps the
/// historical behaviour (open) so an existing deployment does not change under its owner. An unrecognised value
/// means first-user, so a typo cannot open sign-up to the world. Inviting a teammate is a separate path and is
/// never affected by this setting.
/// </summary>
public sealed record RegistrationSettings(string? Value)
{
    public const string SettingName = "SHIPRIGHT__REGISTRATION";

    public const string ClosedMessage = "Registration is closed. Ask an admin to invite you.";

    public RegistrationMode Mode => (Value ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "" or "open" => RegistrationMode.Open,
        "closed" => RegistrationMode.Closed,
        _ => RegistrationMode.FirstUser,
    };

    public static RegistrationSettings FromEnvironment() =>
        new(Environment.GetEnvironmentVariable(SettingName));

    /// <summary>True when a brand-new person may create an account right now.</summary>
    public async Task<bool> AllowsNewAccountAsync(RegistrationService registration) => Mode switch
    {
        RegistrationMode.Open => true,
        RegistrationMode.Closed => false,
        _ => !await registration.AnyAccountsAsync(),
    };
}
