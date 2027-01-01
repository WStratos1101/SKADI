// © 2026 Wstratos & Nguyen Gia Bao. All rights reserved.
#if !IS_WINDOWS
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace MacSkua.Skadi.Views;

public partial class UltraAllReplayDialog : Window
{
    public UltraAllReplayDialog()
    {
        InitializeComponent();
    }

    public UltraAllReplayDialog(string? subtitle) : this()
    {
        if (!string.IsNullOrWhiteSpace(subtitle) && SubtitleText is not null)
            SubtitleText.Text = subtitle;
    }

    public bool Result { get; private set; }

    private void YesButton_Click(object? sender, RoutedEventArgs e)
    {
        Result = true;
        Close(true);
    }

    private void NoButton_Click(object? sender, RoutedEventArgs e)
    {
        Result = false;
        Close(false);
    }
}
#endif
