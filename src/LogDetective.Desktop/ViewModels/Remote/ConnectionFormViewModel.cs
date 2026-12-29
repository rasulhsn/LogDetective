using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LogDetective.Application.Remote;
using LogDetective.Desktop.Services;

namespace LogDetective.Desktop.ViewModels.Remote;

/// <summary>
/// The connection being entered: where the server is (step 1) and how to log in (step 2). The secret stays in this object
/// until it is handed over for connecting and is never read back from the store.
/// </summary>
public sealed partial class ConnectionFormViewModel(IDialogService dialogs, TimeProvider time) : ObservableObject
{
    private RemoteConnectionProfile? _original;

    [ObservableProperty] private string? name;
    [ObservableProperty] private string? host;
    [ObservableProperty] private string port = "22";
    [ObservableProperty] private string? userName;
    [ObservableProperty] private string? initialDirectory;
    [ObservableProperty] private string timeoutSeconds = "15";
    [ObservableProperty] private string keepAliveSeconds = "30";
    [ObservableProperty] private string reconnectAttempts = "10";
    [ObservableProperty] private string firstDelaySeconds = "1";
    [ObservableProperty] private string maxDelaySeconds = "60";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPassword), nameof(IsPrivateKey), nameof(IsAgent), nameof(HasKnownSecret), nameof(CanKeepSecret))]
    private RemoteAuthentication authentication;

    [ObservableProperty] private string? privateKeyPath;
    [ObservableProperty] private string? secret;
    [ObservableProperty] private bool keepSecret;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasKnownSecret))]
    private bool isSecretKnown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErrors))]
    private IReadOnlyList<string> errors = [];

    public bool HasErrors => Errors.Count > 0;

    public bool IsPassword { get => Authentication == RemoteAuthentication.Password; set => Choose(value, RemoteAuthentication.Password); }

    public bool IsPrivateKey { get => Authentication == RemoteAuthentication.PrivateKey; set => Choose(value, RemoteAuthentication.PrivateKey); }

    public bool IsAgent { get => Authentication == RemoteAuthentication.Agent; set => Choose(value, RemoteAuthentication.Agent); }

    /// <summary>A password or passphrase was entered earlier and is used unless a new one is typed.</summary>
    public bool HasKnownSecret => IsSecretKnown && _original is not null && Authentication == _original.Authentication && !IsAgent;

    public bool CanKeepSecret => !IsAgent;

    public string? ProfileId => _original?.Id;

    /// <summary>Fills the form. Null begins a new connection.</summary>
    public void Load(RemoteConnectionProfile? profile, bool isSecretKnown)
    {
        _original = profile;
        var values = profile ?? new RemoteConnectionProfile { Id = string.Empty, Name = string.Empty, Host = string.Empty, UserName = string.Empty };
        (Name, Host, Port, UserName) = (values.Name, values.Host, Text(values.Port), values.UserName);
        (InitialDirectory, PrivateKeyPath, Secret) = (values.InitialDirectory, values.PrivateKeyPath, null);
        (TimeoutSeconds, KeepAliveSeconds) = (Text(values.ConnectTimeout.TotalSeconds), Text(values.KeepAlive.TotalSeconds));
        (ReconnectAttempts, FirstDelaySeconds, MaxDelaySeconds) =
            (Text(values.Reconnect.MaxAttempts), Text(values.Reconnect.FirstDelay.TotalSeconds), Text(values.Reconnect.MaxDelay.TotalSeconds));
        Authentication = values.Authentication;
        IsSecretKnown = isSecretKnown;
        KeepSecret = profile is null || profile.SecretReference is not null;
        Errors = [];
        OnPropertyChanged(nameof(HasKnownSecret));
    }

    /// <summary>The profile the form describes, or null when something in it is not valid; <see cref="Errors"/> then says what.</summary>
    /// <param name="withAuthentication">False checks only the first step.</param>
    public RemoteConnectionProfile? Build(bool withAuthentication)
    {
        var problems = new List<string>();
        var profile = (_original ?? new RemoteConnectionProfile { Id = RemoteConnectionProfile.NewId(), Name = string.Empty, Host = string.Empty, UserName = string.Empty, CreatedAt = time.GetUtcNow() }) with
        {
            Host = Host?.Trim() ?? string.Empty,
            UserName = UserName?.Trim() ?? string.Empty,
            Port = (int)Number(Port, "The port", problems),
            InitialDirectory = string.IsNullOrWhiteSpace(InitialDirectory) ? null : InitialDirectory.Trim(),
            ConnectTimeout = Seconds(TimeoutSeconds, "The connection timeout", problems),
            KeepAlive = Seconds(KeepAliveSeconds, "The keep-alive interval", problems),
            Reconnect = new ReconnectSettings
            {
                MaxAttempts = (int)Number(ReconnectAttempts, "The number of attempts", problems),
                FirstDelay = Seconds(FirstDelaySeconds, "The first pause", problems),
                MaxDelay = Seconds(MaxDelaySeconds, "The longest pause", problems),
            },
            Authentication = withAuthentication ? Authentication : RemoteAuthentication.Password,
            PrivateKeyPath = withAuthentication && IsPrivateKey && !string.IsNullOrWhiteSpace(PrivateKeyPath) ? PrivateKeyPath.Trim() : null,
        };
        profile = profile with { Name = string.IsNullOrWhiteSpace(Name) ? profile.Address : Name.Trim() };

        // A number that cannot be read was already reported; its placeholder must not produce a second message.
        if (problems.Count == 0)
        {
            problems.AddRange(profile.Validate());
        }

        if (withAuthentication && IsPassword && !HasKnownSecret && string.IsNullOrEmpty(Secret))
        {
            problems.Add("Enter the password.");
        }

        Errors = problems;
        return problems.Count == 0 ? profile : null;
    }

    /// <summary>The form now describes a saved profile; the typed secret is no longer needed.</summary>
    public void Saved(RemoteConnectionProfile profile, bool isSecretKnown)
    {
        _original = profile;
        (Name, Secret, IsSecretKnown) = (profile.Name, null, isSecretKnown);
        OnPropertyChanged(nameof(HasKnownSecret));
    }

    /// <summary>True when saving would change nothing, so connections that are in use can stay open.</summary>
    public bool IsUnchanged(RemoteConnectionProfile profile) =>
        profile == _original && string.IsNullOrEmpty(Secret) && (IsAgent || KeepSecret == (profile.SecretReference is not null) || !IsSecretKnown);

    [RelayCommand]
    private void ChooseKey()
    {
        if (dialogs.OpenFile("Choose a private key", "All files|*.*|PuTTY keys|*.ppk|PEM files|*.pem") is { } file)
        {
            PrivateKeyPath = file;
        }
    }

    private void Choose(bool chosen, RemoteAuthentication value)
    {
        if (chosen)
        {
            // What was typed for one way of logging in must not be sent as another kind of secret.
            Secret = null;
            Authentication = value;
        }
    }

    private static TimeSpan Seconds(string? text, string what, List<string> problems) => TimeSpan.FromSeconds(Number(text, what, problems));

    private static double Number(string? text, string what, List<string> problems)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number is >= 0 and <= 1_000_000)
        {
            return number;
        }

        problems.Add($"{what} must be a number.");
        return 1;
    }

    private static string Text(double number) => number.ToString(CultureInfo.InvariantCulture);
}
