namespace LogDetective.Application.Masking;

public enum SensitiveGroup
{
    /// <summary>Gives access to something. It must be replaced when it was written to a log.</summary>
    Credential = 0,

    /// <summary>Can identify a person. Whether it may be logged depends on the purpose and the law, not on this application.</summary>
    Personal,
}

public sealed record SensitiveKind(string Id, string Name, SensitiveGroup Group);

/// <summary>Kinds of confidential values that are recognised without configuration.</summary>
public static class SensitiveKinds
{
    public static readonly SensitiveKind Password = new("password", "Password", SensitiveGroup.Credential);
    public static readonly SensitiveKind ApiKey = new("api-key", "API key or secret key", SensitiveGroup.Credential);
    public static readonly SensitiveKind AccessToken = new("access-token", "Access token", SensitiveGroup.Credential);
    public static readonly SensitiveKind RefreshToken = new("refresh-token", "Refresh token", SensitiveGroup.Credential);
    public static readonly SensitiveKind Authorization = new("authorization", "Authorization header", SensitiveGroup.Credential);
    public static readonly SensitiveKind Jwt = new("jwt", "JSON Web Token", SensitiveGroup.Credential);
    public static readonly SensitiveKind ConnectionString = new("connection-string", "Connection string with a password", SensitiveGroup.Credential);
    public static readonly SensitiveKind Session = new("session", "Session ID or cookie", SensitiveGroup.Credential);
    public static readonly SensitiveKind PrivateKey = new("private-key", "Private key", SensitiveGroup.Credential);
    public static readonly SensitiveKind UrlParameter = new("url-parameter", "Secret in a URL", SensitiveGroup.Credential);
    public static readonly SensitiveKind CustomSecret = new("custom-secret", "Confidential field of the application", SensitiveGroup.Credential);
    public static readonly SensitiveKind Email = new("email", "E-mail address", SensitiveGroup.Personal);
    public static readonly SensitiveKind Phone = new("phone", "Phone number", SensitiveGroup.Personal);
    public static readonly SensitiveKind Card = new("card", "Payment card number", SensitiveGroup.Personal);
    public static readonly SensitiveKind PersonalId = new("personal-id", "Personal identifier", SensitiveGroup.Personal);

    public static IReadOnlyList<SensitiveKind> All { get; } =
        [Password, ApiKey, AccessToken, RefreshToken, Authorization, Jwt, ConnectionString, Session, PrivateKey, UrlParameter, CustomSecret, Email, Phone, Card, PersonalId];

    /// <summary>The kind of a value by the normalized name of its field. Names that end like this count too: <c>dbPassword</c>.</summary>
    internal static readonly (string Name, SensitiveKind Kind, bool IsSuffix)[] FieldNames =
    [
        ("password", Password, true), ("passwd", Password, true), ("pwd", Password, true), ("passphrase", Password, true), ("secret", Password, true),
        ("apikey", ApiKey, true), ("accesskey", ApiKey, true), ("secretkey", ApiKey, true), ("accountkey", ApiKey, true), ("sharedaccesskey", ApiKey, true), ("privatekey", ApiKey, true),
        ("refreshtoken", RefreshToken, true),
        ("accesstoken", AccessToken, true), ("authtoken", AccessToken, true), ("idtoken", AccessToken, true), ("bearertoken", AccessToken, true), ("csrftoken", AccessToken, true),
        ("token", AccessToken, false),
        ("sessiontoken", Session, true), ("sessionid", Session, true), ("sessid", Session, true), ("sid", Session, false), ("cookie", Session, false), ("setcookie", Session, false),
        ("authorization", Authorization, true),
        ("connectionstring", ConnectionString, true),
        ("email", Email, true), ("emailaddress", Email, true),
        ("phone", Phone, true), ("phonenumber", Phone, true), ("mobile", Phone, false), ("mobilenumber", Phone, true), ("telephone", Phone, true), ("msisdn", Phone, false),
        ("cardnumber", Card, true), ("creditcard", Card, true),
        ("firstname", PersonalId, false), ("lastname", PersonalId, false), ("fullname", PersonalId, false), ("surname", PersonalId, false), ("birthdate", PersonalId, false),
        ("dateofbirth", PersonalId, false), ("dob", PersonalId, false), ("ssn", PersonalId, false), ("socialsecuritynumber", PersonalId, false), ("passportnumber", PersonalId, false),
        ("nationalid", PersonalId, false), ("taxid", PersonalId, false), ("driverlicense", PersonalId, false), ("streetaddress", PersonalId, false), ("homeaddress", PersonalId, false),
        ("iban", PersonalId, false),
    ];

    /// <summary>Names that are too general on their own, but not in the query of a URL.</summary>
    internal static readonly string[] UrlNames = ["sig", "signature", "key", "code", "auth", "ticket"];
}

/// <summary>A place in a text. The value itself is deliberately not part of it.</summary>
/// <param name="Field">Name of the field that holds the value, when it has one.</param>
public readonly record struct SensitiveMatch(SensitiveKind Kind, int Start, int Length, string? Field);

/// <summary>What to search for in addition to the built-in kinds, and what to leave out.</summary>
public sealed record SensitiveScanOptions
{
    public static readonly SensitiveScanOptions Default = new();

    /// <summary>Patterns of values that look confidential and are not.</summary>
    public IReadOnlyList<string> AllowedValues { get; init; } = [];

    public IReadOnlyList<string> UncheckedFields { get; init; } = [];

    public IReadOnlyList<string> SecretFields { get; init; } = [];

    public IReadOnlyList<string> PersonalFields { get; init; } = [];

    /// <summary>Own patterns. A named group <c>value</c> or the first group limits what is hidden.</summary>
    public IReadOnlyList<(string Name, string Pattern, bool IsPersonal)> Patterns { get; init; } = [];
}
