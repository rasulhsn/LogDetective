using System.Windows;
using System.Windows.Controls;

namespace LogDetective.Desktop.Controls;

/// <summary>
/// Lets a <see cref="PasswordBox"/> push what the user types to a view model property. The value flows one way:
/// a stored secret is never read back into the box. Setting the bound value to null clears the box.
/// </summary>
public static class PasswordBoxBinding
{
    public static readonly DependencyProperty SecretProperty = DependencyProperty.RegisterAttached(
        "Secret", typeof(string), typeof(PasswordBoxBinding),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSecretChanged));

    private static readonly DependencyProperty IsUpdatingProperty =
        DependencyProperty.RegisterAttached("IsUpdating", typeof(bool), typeof(PasswordBoxBinding));

    private static readonly DependencyProperty IsHookedProperty =
        DependencyProperty.RegisterAttached("IsHooked", typeof(bool), typeof(PasswordBoxBinding));

    /// <summary>Set to true on the PasswordBox so typing is forwarded even before the bound value first changes.</summary>
    public static readonly DependencyProperty AttachProperty = DependencyProperty.RegisterAttached(
        "Attach", typeof(bool), typeof(PasswordBoxBinding), new PropertyMetadata(false, OnAttachChanged));

    public static bool GetAttach(DependencyObject obj) => (bool)obj.GetValue(AttachProperty);

    public static void SetAttach(DependencyObject obj, bool value) => obj.SetValue(AttachProperty, value);

    private static void OnAttachChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PasswordBox box && e.NewValue is true && !(bool)box.GetValue(IsHookedProperty))
        {
            box.SetValue(IsHookedProperty, true);
            box.PasswordChanged += OnPasswordChanged;
        }
    }

    public static string? GetSecret(DependencyObject obj) => (string?)obj.GetValue(SecretProperty);

    public static void SetSecret(DependencyObject obj, string? value) => obj.SetValue(SecretProperty, value);

    private static void OnSecretChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox box)
        {
            return;
        }

        if (!(bool)box.GetValue(IsHookedProperty))
        {
            box.SetValue(IsHookedProperty, true);
            box.PasswordChanged += OnPasswordChanged;
        }

        if (!(bool)box.GetValue(IsUpdatingProperty) && string.IsNullOrEmpty(e.NewValue as string) && box.Password.Length > 0)
        {
            box.Clear();
        }
    }

    private static void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        var box = (PasswordBox)sender;
        box.SetValue(IsUpdatingProperty, true);
        SetSecret(box, box.Password);
        box.SetValue(IsUpdatingProperty, false);
    }
}
