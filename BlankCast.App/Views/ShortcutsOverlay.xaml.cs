using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace BlankCast.App.Views;

public sealed partial class ShortcutsOverlay : UserControl
{
    public event Action? Closed;

    public ShortcutsOverlay()
    {
        InitializeComponent();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Closed?.Invoke();
    private void Scrim_PointerPressed(object sender, PointerRoutedEventArgs e) => Closed?.Invoke();
}
