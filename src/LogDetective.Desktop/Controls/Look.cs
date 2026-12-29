using System.Windows;
using System.Windows.Media;

namespace LogDetective.Desktop.Controls;

/// <summary>Extra appearance values that the control templates use.</summary>
public static class Look
{
    /// <summary>Icon in front of the content of a button.</summary>
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached("Icon", typeof(string), typeof(Look));

    /// <summary>Colour that fades in under the mouse.</summary>
    public static readonly DependencyProperty HoverProperty = DependencyProperty.RegisterAttached("Hover", typeof(Brush), typeof(Look));

    /// <summary>Colour of the dot of a filter chip.</summary>
    public static readonly DependencyProperty DotProperty = DependencyProperty.RegisterAttached("Dot", typeof(Brush), typeof(Look));

    public static string? GetIcon(DependencyObject element) => (string?)element.GetValue(IconProperty);

    public static void SetIcon(DependencyObject element, string? value) => element.SetValue(IconProperty, value);

    public static Brush? GetHover(DependencyObject element) => (Brush?)element.GetValue(HoverProperty);

    public static void SetHover(DependencyObject element, Brush? value) => element.SetValue(HoverProperty, value);

    public static Brush? GetDot(DependencyObject element) => (Brush?)element.GetValue(DotProperty);

    public static void SetDot(DependencyObject element, Brush? value) => element.SetValue(DotProperty, value);
}

/// <summary>Symbols of the icon font that is part of Windows (Segoe Fluent Icons, or Segoe MDL2 Assets on Windows 10).</summary>
public static class Icons
{
    public const string Home = "\uE80F";
    public const string Search = "\uE721";
    public const string Code = "\uE943";
    public const string Steps = "\uE9D5";
    public const string Flow = "\uECA5";
    public const string Bulb = "\uEA80";
    public const string Bug = "\uEBE8";
    public const string Link = "\uE71B";
    public const string Chart = "\uE9D2";
    public const string Compare = "\uE8AB";
    public const string Note = "\uE70B";
    public const string Report = "\uE8A5";
    public const string Source = "\uEDA2";
    public const string Sliders = "\uE9E9";
    public const string Settings = "\uE713";
    public const string Menu = "\uE700";
    public const string Panel = "\uE90C";
    public const string Theme = "\uE793";
    public const string Workspace = "\uE821";
    public const string Add = "\uE710";
    public const string Close = "\uE711";
    public const string Play = "\uE768";
    public const string Pause = "\uE769";
    public const string Stop = "\uE71A";
    public const string ToStart = "\uE892";
    public const string Previous = "\uE76B";
    public const string Next = "\uE76C";
    public const string Save = "\uE74E";
    public const string Export = "\uEDE1";
    public const string Import = "\uE8B5";
    public const string File = "\uE8E5";
    public const string Folder = "\uE8B7";
    public const string Delete = "\uE74D";
    public const string Edit = "\uE70F";
    public const string History = "\uE81C";
    public const string Clock = "\uE823";
    public const string Bookmark = "\uE734";
    public const string Refresh = "\uE72C";
    public const string Copy = "\uE8C8";
    public const string Reset = "\uE7A7";
    public const string Select = "\uE8B0";
    public const string Server = "\uE968";
    public const string Up = "\uE74A";
    public const string Star = "\uE734";
    public const string StarFilled = "\uE735";
    public const string Shield = "\uEA18";
    public const string Warning = "\uE7BA";
}
